using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-08")]
public class TokenServiceTests
{
    private static readonly UserInfo Ann = new(Guid.NewGuid(), "ann@example.com", "Ann", true);

    private readonly PostgresFixture _postgres;

    public TokenServiceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<(InfrastructureHarness Harness, string ConnectionString, Guid UserId)> StartAsync()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var harness = InfrastructureHarness.Create(connectionString);
        await using var scope = harness.NewScope();
        var created = await scope.ServiceProvider.GetRequiredService<IIdentityService>()
            .CreateUserAsync("ann@example.com", "correct horse battery", "Ann", TestContext.Current.CancellationToken);
        return (harness, connectionString, created.Value.Id);
    }

    private static async Task<IssuedRefreshToken> IssueAsync(InfrastructureHarness harness, Guid userId)
    {
        await using var scope = harness.NewScope();
        return await scope.ServiceProvider.GetRequiredService<ITokenService>().IssueRefreshTokenAsync(userId, TestContext.Current.CancellationToken);
    }

    private static async Task<Result<RotatedRefreshToken>> RotateAsync(InfrastructureHarness harness, string raw)
    {
        await using var scope = harness.NewScope();
        return await scope.ServiceProvider.GetRequiredService<ITokenService>().RotateRefreshTokenAsync(raw, TestContext.Current.CancellationToken);
    }

    private static string Sha256(string raw) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static Task<long> ActiveCountAsync(string connectionString, Guid userId)
        => Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM identity.refresh_token WHERE user_id = @u AND revoked_at IS NULL", ("u", userId));

    // ---- refresh tokens

    [DockerFact]
    public async Task Issue_StoresOnlyTheHashOfTheToken()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;

        var issued = await IssueAsync(harness, userId);

        issued.RawValue.Length.ShouldBeGreaterThanOrEqualTo(43);
        issued.ExpiresAt.ShouldBe(harness.Time.GetUtcNow().AddDays(14));
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM identity.refresh_token WHERE token_hash = @h", ("h", Sha256(issued.RawValue)))).ShouldBe(1);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM identity.refresh_token WHERE token_hash = @raw", ("raw", issued.RawValue))).ShouldBe(0);
    }

    [DockerFact]
    public async Task Issue_TokensAreUnique()
    {
        var (harness, _, userId) = await StartAsync();
        await using var _ = harness;

        var tokens = new[] { await IssueAsync(harness, userId), await IssueAsync(harness, userId), await IssueAsync(harness, userId) };

        tokens.Select(t => t.RawValue).Distinct().Count().ShouldBe(3);
    }

    [DockerFact]
    public async Task Rotate_Valid_RevokesTheOldTokenAndLinksTheNewOne()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        var issued = await IssueAsync(harness, userId);
        harness.Time.Advance(TimeSpan.FromMinutes(5));

        var rotated = await RotateAsync(harness, issued.RawValue);

        rotated.Value.UserId.ShouldBe(userId);
        rotated.Value.NewRawValue.ShouldNotBe(issued.RawValue);
        rotated.Value.ExpiresAt.ShouldBe(harness.Time.GetUtcNow().AddDays(14));
        var link = await Sql.ScalarAsync<string>(
            connectionString,
            "SELECT (old.revoked_at IS NOT NULL) || '|' || (old.replaced_by_id = new.id) FROM identity.refresh_token old JOIN identity.refresh_token new ON new.token_hash = @new WHERE old.token_hash = @old",
            ("new", Sha256(rotated.Value.NewRawValue)),
            ("old", Sha256(issued.RawValue)));
        link.ShouldBe("true|true");
        (await ActiveCountAsync(connectionString, userId)).ShouldBe(1);
        (await RotateAsync(harness, rotated.Value.NewRawValue)).IsSuccess.ShouldBeTrue();
    }

    [DockerFact]
    public async Task Rotate_UnknownToken_IsInvalid()
    {
        var (harness, _, _) = await StartAsync();
        await using var _ = harness;

        var result = await RotateAsync(harness, "never-issued");

        result.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        result.Error.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [DockerFact]
    public async Task Rotate_ExpiredToken_IsInvalid()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        var issued = await IssueAsync(harness, userId);
        harness.Time.Advance(TimeSpan.FromDays(14) + TimeSpan.FromSeconds(1));

        var result = await RotateAsync(harness, issued.RawValue);

        result.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM identity.refresh_token WHERE revoked_at IS NOT NULL")).ShouldBe(0);
    }

    [DockerFact]
    public async Task Rotate_ReuseWithinTheGraceWindow_FailsButKeepsTheChain()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        var issued = await IssueAsync(harness, userId);
        var rotated = await RotateAsync(harness, issued.RawValue);
        harness.Time.Advance(TimeSpan.FromSeconds(5));

        var reuse = await RotateAsync(harness, issued.RawValue);

        reuse.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        (await ActiveCountAsync(connectionString, userId)).ShouldBe(1);
        (await RotateAsync(harness, rotated.Value.NewRawValue)).IsSuccess.ShouldBeTrue("the legitimate holder of the new token is not logged out");
    }

    [DockerFact]
    public async Task Rotate_ReuseAfterTheGraceWindow_RevokesEveryActiveTokenOfTheUser()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        var otherDevice = await IssueAsync(harness, userId);
        var issued = await IssueAsync(harness, userId);
        var rotated = await RotateAsync(harness, issued.RawValue);
        (await ActiveCountAsync(connectionString, userId)).ShouldBe(2);
        harness.Time.Advance(TimeSpan.FromSeconds(11));

        var reuse = await RotateAsync(harness, issued.RawValue);

        reuse.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        (await ActiveCountAsync(connectionString, userId)).ShouldBe(0);
        (await RotateAsync(harness, rotated.Value.NewRawValue)).IsFailure.ShouldBeTrue();
        (await RotateAsync(harness, otherDevice.RawValue)).IsFailure.ShouldBeTrue();
    }

    [DockerFact]
    public async Task Rotate_ReuseOfATheftSuspect_DoesNotTouchOtherUsers()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        Guid otherUser;
        await using (var scope = harness.NewScope())
        {
            otherUser = (await scope.ServiceProvider.GetRequiredService<IIdentityService>()
                .CreateUserAsync("bob@example.com", "correct horse battery", "Bob", TestContext.Current.CancellationToken)).Value.Id;
        }

        var bobsToken = await IssueAsync(harness, otherUser);
        var issued = await IssueAsync(harness, userId);
        await RotateAsync(harness, issued.RawValue);
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        await RotateAsync(harness, issued.RawValue);

        (await ActiveCountAsync(connectionString, otherUser)).ShouldBe(1);
        (await RotateAsync(harness, bobsToken.RawValue)).IsSuccess.ShouldBeTrue();
    }

    [DockerFact]
    public async Task Rotate_LoggedOutToken_IsInvalidAndDoesNotTriggerTheftHandling()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        var loggedOut = await IssueAsync(harness, userId);
        var other = await IssueAsync(harness, userId);
        await using (var scope = harness.NewScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITokenService>().RevokeRefreshTokenAsync(loggedOut.RawValue, TestContext.Current.CancellationToken);
        }

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var result = await RotateAsync(harness, loggedOut.RawValue);

        result.Error!.Code.ShouldBe("auth.invalid_refresh_token");
        (await ActiveCountAsync(connectionString, userId)).ShouldBe(1);
        (await RotateAsync(harness, other.RawValue)).IsSuccess.ShouldBeTrue();
    }

    [DockerFact]
    public async Task Rotate_TwoConcurrentRefreshesOfTheSameToken_OnlyOneWins()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        var issued = await IssueAsync(harness, userId);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => RotateAsync(harness, issued.RawValue))));

        results.Count(r => r.IsSuccess).ShouldBe(1);
        results.Where(r => r.IsFailure).ShouldAllBe(r => r.Error!.Code == "auth.invalid_refresh_token");
        (await ActiveCountAsync(connectionString, userId)).ShouldBe(1);
    }

    [DockerFact]
    public async Task Revoke_MakesTheTokenUnusable_AndUnknownTokensAreIgnored()
    {
        var (harness, _, userId) = await StartAsync();
        await using var _ = harness;
        var issued = await IssueAsync(harness, userId);

        await using (var scope = harness.NewScope())
        {
            var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
            await tokens.RevokeRefreshTokenAsync(issued.RawValue, TestContext.Current.CancellationToken);
            await Should.NotThrowAsync(() => tokens.RevokeRefreshTokenAsync("never-issued", TestContext.Current.CancellationToken));
        }

        (await RotateAsync(harness, issued.RawValue)).IsFailure.ShouldBeTrue();
    }

    [DockerFact]
    public async Task DeletingAUser_RemovesTheirRefreshTokens()
    {
        var (harness, connectionString, userId) = await StartAsync();
        await using var _ = harness;
        await IssueAsync(harness, userId);

        await Sql.ExecuteAsync(connectionString, "DELETE FROM identity.asp_net_users WHERE id = @id", ("id", userId));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM identity.refresh_token")).ShouldBe(0);
    }

    // ---- access tokens

    private static TokenValidationParameters ValidationParameters(string key = InfrastructureHarness.SigningKey) => new()
    {
        ValidIssuer = "planner-test",
        ValidAudience = "planner-web",
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
        ValidateLifetime = false,
        ClockSkew = TimeSpan.Zero,
    };

    [DockerFact]
    public async Task AccessToken_HasSubjectNameAndJtiButNoRoles_AndExpiresInFifteenMinutes()
    {
        var (harness, _, _) = await StartAsync();
        await using var _ = harness;
        await using var scope = harness.NewScope();

        var access = scope.ServiceProvider.GetRequiredService<ITokenService>().CreateAccessToken(Ann);

        access.ExpiresAt.ShouldBe(harness.Time.GetUtcNow().AddMinutes(15));
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(access.Value, ValidationParameters());
        validation.IsValid.ShouldBeTrue();
        var claims = validation.ClaimsIdentity.Claims.ToDictionary(c => c.Type, c => c.Value);
        claims["sub"].ShouldBe(Ann.Id.ToString());
        claims["name"].ShouldBe("Ann");
        claims["jti"].ShouldNotBeNullOrEmpty();
        claims.Keys.ShouldNotContain("role");
        claims.Keys.ShouldNotContain("roles");
        claims.Keys.ShouldNotContain("email");
        validation.SecurityToken.ValidTo.ShouldBe(access.ExpiresAt.UtcDateTime, TimeSpan.FromSeconds(1));
    }

    [DockerFact]
    public async Task AccessToken_IsRejectedWithAnotherKey_AndAfterExpiry()
    {
        var (harness, _, _) = await StartAsync();
        await using var _ = harness;
        await using var scope = harness.NewScope();
        var access = scope.ServiceProvider.GetRequiredService<ITokenService>().CreateAccessToken(Ann);

        (await new JsonWebTokenHandler().ValidateTokenAsync(access.Value, ValidationParameters("another-signing-key-another-signing-key-0000"))).IsValid.ShouldBeFalse();

        var expiredCheck = ValidationParameters();
        expiredCheck.ValidateLifetime = true;
        expiredCheck.LifetimeValidator = (_, expires, _, _) => expires > harness.Time.GetUtcNow().AddMinutes(16).UtcDateTime;
        (await new JsonWebTokenHandler().ValidateTokenAsync(access.Value, expiredCheck)).IsValid.ShouldBeFalse();
    }

    [DockerFact]
    public async Task AccessTokens_OfTheSameUser_DifferByJti()
    {
        var (harness, _, _) = await StartAsync();
        await using var _ = harness;
        await using var scope = harness.NewScope();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();

        tokens.CreateAccessToken(Ann).Value.ShouldNotBe(tokens.CreateAccessToken(Ann).Value);
    }
}
