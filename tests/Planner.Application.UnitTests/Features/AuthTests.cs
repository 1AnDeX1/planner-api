using Planner.Application.Common;
using Planner.Application.Features.Auth;
using Planner.Application.UnitTests.Fakes;

namespace Planner.Application.UnitTests.Features;

[Trait("UC", "UC-08")]
public class AuthTests
{
    private const string GoodPassword = "correct horse battery";

    private readonly FakeIdentityService _identity = new();
    private readonly FakeTokenService _tokens = new();

    private RegisterHandler Register(bool allowRegistration = true) => new(Opts.Auth(allowRegistration), _identity, _tokens);

    private LoginHandler Login() => new(_identity, _tokens);

    private RefreshHandler Refresh() => new(_identity, _tokens);

    private LogoutHandler Logout() => new(_tokens);

    // ---- Register

    [Fact]
    public async Task Register_Success_ReturnsTokensAndNormalizesEmail()
    {
        var result = await Register().HandleAsync(new RegisterCommand("  Ann@Example.COM ", GoodPassword, "  Ann  "), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        _identity.CreatedEmails.ShouldBe(["ann@example.com"]);
        result.Value.User.DisplayName.ShouldBe("Ann");
        result.Value.AccessToken.ShouldStartWith("access-for-");
        result.Value.RefreshToken.ShouldNotBeNullOrEmpty();
        _tokens.ActiveTokens.ShouldContain(result.Value.RefreshToken);
    }

    [Fact]
    public async Task Register_Disabled_ReturnsForbiddenAndCreatesNothing()
    {
        var result = await Register(allowRegistration: false).HandleAsync(new RegisterCommand("a@b.co", GoodPassword, "Ann"), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.registration_disabled");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        _identity.CreatedEmails.ShouldBeEmpty();
    }

    [Fact]
    public async Task Register_EmailTaken_ReturnsConflict()
    {
        _identity.AddUser("a@b.co", GoodPassword);

        var result = await Register().HandleAsync(new RegisterCommand("A@B.co", GoodPassword, "Ann"), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.email_taken");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        _tokens.ActiveTokens.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", "required")]
    [InlineData("   ", "required")]
    [InlineData("no-at-sign", "invalid_format")]
    [InlineData("@nothing.com", "invalid_format")]
    public void RegisterValidator_Email_ReportsCode(string email, string code)
        => CodesOf(new RegisterCommand(email, GoodPassword, "Ann"), nameof(RegisterCommand.Email)).ShouldBe([code]);

    [Fact]
    public void RegisterValidator_EmailTooLong_ReportsTooLong()
        => CodesOf(new RegisterCommand(new string('a', 250) + "@b.co", GoodPassword, "Ann"), nameof(RegisterCommand.Email)).ShouldBe(["too_long"]);

    [Theory]
    [InlineData("", "required")]
    [InlineData("short", "password_too_short")]
    [InlineData("123456789", "password_too_short")]
    public void RegisterValidator_Password_ReportsCode(string password, string code)
        => CodesOf(new RegisterCommand("a@b.co", password, "Ann"), nameof(RegisterCommand.Password)).ShouldBe([code]);

    [Fact]
    public void RegisterValidator_PasswordBoundaries()
    {
        CodesOf(new RegisterCommand("a@b.co", new string('x', 10), "Ann"), nameof(RegisterCommand.Password)).ShouldBeEmpty();
        CodesOf(new RegisterCommand("a@b.co", new string('x', 128), "Ann"), nameof(RegisterCommand.Password)).ShouldBeEmpty();
        CodesOf(new RegisterCommand("a@b.co", new string('x', 129), "Ann"), nameof(RegisterCommand.Password)).ShouldBe(["too_long"]);
    }

    [Theory]
    [InlineData("", "required")]
    [InlineData("  ", "required")]
    public void RegisterValidator_DisplayName_Required(string name, string code)
        => CodesOf(new RegisterCommand("a@b.co", GoodPassword, name), nameof(RegisterCommand.DisplayName)).ShouldBe([code]);

    [Fact]
    public void RegisterValidator_DisplayNameBoundaries()
    {
        CodesOf(new RegisterCommand("a@b.co", GoodPassword, new string('n', 100)), nameof(RegisterCommand.DisplayName)).ShouldBeEmpty();
        CodesOf(new RegisterCommand("a@b.co", GoodPassword, new string('n', 101)), nameof(RegisterCommand.DisplayName)).ShouldBe(["too_long"]);
    }

    [Fact]
    public void RegisterValidator_ValidCommand_HasNoErrors()
        => new RegisterValidator().Validate(new RegisterCommand("a@b.co", GoodPassword, "Ann")).IsValid.ShouldBeTrue();

    private static string[] CodesOf(RegisterCommand command, string property)
        => new RegisterValidator().Validate(command).Errors.Where(e => e.PropertyName == property).Select(e => e.ErrorCode).ToArray();

    // ---- Login

    [Fact]
    public async Task Login_Success_ReturnsTokens()
    {
        var user = _identity.AddUser("a@b.co", GoodPassword, "Ann");

        var result = await Login().HandleAsync(new LoginCommand(" A@B.co ", GoodPassword), CancellationToken.None);

        result.Value.User.ShouldBe(new AuthUser(user.Id, "Ann"));
        result.Value.AccessToken.ShouldBe($"access-for-{user.Id}");
        _tokens.ActiveTokens.ShouldContain(result.Value.RefreshToken);
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsInvalidCredentials()
    {
        _identity.AddUser("a@b.co", GoodPassword);

        var result = await Login().HandleAsync(new LoginCommand("a@b.co", "wrong"), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.invalid_credentials");
        result.Error.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task Login_UnknownAndInactiveUsers_GetTheSameCodeAsAWrongPassword()
    {
        _identity.AddUser("off@b.co", GoodPassword, isActive: false);

        var unknown = await Login().HandleAsync(new LoginCommand("nobody@b.co", GoodPassword), CancellationToken.None);
        var inactive = await Login().HandleAsync(new LoginCommand("off@b.co", GoodPassword), CancellationToken.None);

        unknown.Error!.Code.ShouldBe("auth.invalid_credentials");
        inactive.Error!.Code.ShouldBe("auth.invalid_credentials");
        inactive.Error.Type.ShouldBe(unknown.Error.Type);
    }

    [Fact]
    public async Task Login_AfterTooManyFailures_ReturnsLockedOut()
    {
        _identity.AddUser("a@b.co", GoodPassword);
        for (var i = 0; i < FakeIdentityService.MaxFailures; i++)
        {
            await Login().HandleAsync(new LoginCommand("a@b.co", "wrong"), CancellationToken.None);
        }

        var result = await Login().HandleAsync(new LoginCommand("a@b.co", GoodPassword), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.locked_out");
    }

    [Theory]
    [InlineData("", "x", "email")]
    [InlineData("a@b.co", "", "password")]
    public void LoginValidator_MissingFields_AreRequired(string email, string password, string field)
    {
        var errors = new LoginValidator().Validate(new LoginCommand(email, password)).Errors;

        errors.Select(e => (e.PropertyName.ToLowerInvariant(), e.ErrorCode)).ShouldContain((field, "required"));
    }

    // ---- Refresh / Logout

    [Fact]
    public async Task Refresh_Valid_RotatesTheTokenAndIssuesAccess()
    {
        var user = _identity.AddUser("a@b.co", GoodPassword, "Ann");
        var login = await Login().HandleAsync(new LoginCommand("a@b.co", GoodPassword), CancellationToken.None);

        var result = await Refresh().HandleAsync(new RefreshCommand(login.Value.RefreshToken), CancellationToken.None);

        result.Value.User.Id.ShouldBe(user.Id);
        result.Value.RefreshToken.ShouldNotBe(login.Value.RefreshToken);
        _tokens.ActiveTokens.ShouldBe([result.Value.RefreshToken]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("never-issued")]
    public async Task Refresh_MissingOrUnknownToken_ReturnsInvalidRefreshToken(string? token)
    {
        var result = await Refresh().HandleAsync(new RefreshCommand(token), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        result.Error.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task Refresh_UsedTwice_SecondUseFails()
    {
        _identity.AddUser("a@b.co", GoodPassword);
        var login = await Login().HandleAsync(new LoginCommand("a@b.co", GoodPassword), CancellationToken.None);
        await Refresh().HandleAsync(new RefreshCommand(login.Value.RefreshToken), CancellationToken.None);

        var second = await Refresh().HandleAsync(new RefreshCommand(login.Value.RefreshToken), CancellationToken.None);

        second.Error!.Code.ShouldBe("auth.invalid_refresh_token");
    }

    [Fact]
    public async Task Refresh_UserDeactivatedMeanwhile_FailsAndRevokesTheNewToken()
    {
        var user = _identity.AddUser("a@b.co", GoodPassword);
        var login = await Login().HandleAsync(new LoginCommand("a@b.co", GoodPassword), CancellationToken.None);
        _identity.Deactivate(user.Id);

        var result = await Refresh().HandleAsync(new RefreshCommand(login.Value.RefreshToken), CancellationToken.None);

        result.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        _tokens.ActiveTokens.ShouldBeEmpty();
    }

    [Fact]
    public async Task Logout_RevokesTheToken()
    {
        _identity.AddUser("a@b.co", GoodPassword);
        var login = await Login().HandleAsync(new LoginCommand("a@b.co", GoodPassword), CancellationToken.None);

        var result = await Logout().HandleAsync(new LogoutCommand(login.Value.RefreshToken), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        _tokens.Revoked.ShouldBe([login.Value.RefreshToken]);
        _tokens.ActiveTokens.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Logout_WithoutToken_SucceedsAndRevokesNothing(string? token)
    {
        var result = await Logout().HandleAsync(new LogoutCommand(token), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        _tokens.Revoked.ShouldBeEmpty();
    }

    [Fact]
    public async Task Logout_UnknownToken_StillSucceeds()
    {
        var result = await Logout().HandleAsync(new LogoutCommand("never-issued"), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void AllAuthCommands_AreMarkedNonTransactional()
    {
        new RegisterCommand("a", "b", "c").ShouldBeAssignableTo<INonTransactionalCommand>();
        new LoginCommand("a", "b").ShouldBeAssignableTo<INonTransactionalCommand>();
        new RefreshCommand("a").ShouldBeAssignableTo<INonTransactionalCommand>();
        new LogoutCommand("a").ShouldBeAssignableTo<INonTransactionalCommand>();
    }
}
