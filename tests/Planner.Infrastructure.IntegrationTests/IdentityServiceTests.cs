using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-08")]
public class IdentityServiceTests
{
    private const string Password = "correct horse battery";

    private readonly PostgresFixture _postgres;

    public IdentityServiceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<(InfrastructureHarness Harness, string ConnectionString)> StartAsync()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        return (InfrastructureHarness.Create(connectionString), connectionString);
    }

    private static async Task<Result<UserInfo>> CreateAsync(InfrastructureHarness harness, string email = "ann@example.com", string password = Password)
    {
        await using var scope = harness.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IIdentityService>()
            .CreateUserAsync(email, password, "Ann", TestContext.Current.CancellationToken);
    }

    private static async Task<Result<UserInfo>> CheckAsync(InfrastructureHarness harness, string email, string password)
    {
        await using var scope = harness.NewScope();
        return await scope.ServiceProvider.GetRequiredService<IIdentityService>()
            .CheckPasswordAsync(email, password, TestContext.Current.CancellationToken);
    }

    [DockerFact]
    public async Task CreateUser_StoresAnActiveUserWithAHashedPassword()
    {
        var (harness, connectionString) = await StartAsync();
        await using var _ = harness;

        var created = await CreateAsync(harness);

        created.Value.ShouldBe(created.Value with { Email = "ann@example.com", DisplayName = "Ann", IsActive = true });
        var row = await Sql.ScalarAsync<string>(
            connectionString,
            "SELECT user_name || '|' || display_name || '|' || is_active || '|' || (password_hash IS NOT NULL) FROM identity.asp_net_users");
        row.ShouldBe("ann@example.com|Ann|true|true");
        (await Sql.ScalarAsync<string>(connectionString, "SELECT password_hash FROM identity.asp_net_users"))!.ShouldNotContain(Password);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM identity.asp_net_users WHERE password_hash = @p", ("p", Password))).ShouldBe(0);
    }

    [DockerFact]
    public async Task CreateUser_DuplicateEmailInAnyCase_IsAConflict()
    {
        var (harness, _) = await StartAsync();
        await using var _ = harness;
        (await CreateAsync(harness, "ann@example.com")).IsSuccess.ShouldBeTrue();

        var duplicate = await CreateAsync(harness, "ANN@Example.com");

        duplicate.Error!.Code.ShouldBe("auth.email_taken");
        duplicate.Error.Type.ShouldBe(ErrorType.Conflict);
    }

    [DockerFact]
    public async Task CreateUser_ShortPassword_IsAValidationErrorWithTheFieldCode()
    {
        var (harness, _) = await StartAsync();
        await using var _ = harness;

        var result = await CreateAsync(harness, password: "short");

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors!["password"].ShouldBe(["password_too_short"]);
    }

    [DockerFact]
    public async Task CreateUser_MalformedEmail_IsAValidationErrorWithTheFieldCode()
    {
        var (harness, _) = await StartAsync();
        await using var _ = harness;

        var result = await CreateAsync(harness, email: "not-an-email");

        result.Error!.FieldErrors!["email"].ShouldBe(["invalid_format"]);
    }

    [DockerFact]
    public async Task CheckPassword_Correct_ReturnsTheUserAndRecordsTheLoginTime()
    {
        var (harness, connectionString) = await StartAsync();
        await using var _ = harness;
        var created = await CreateAsync(harness);
        harness.Time.Advance(TimeSpan.FromHours(3));

        var result = await CheckAsync(harness, "ann@example.com", Password);

        result.Value.Id.ShouldBe(created.Value.Id);
        var loginAt = await Sql.ScalarAsync<DateTime>(connectionString, "SELECT last_login_at FROM identity.asp_net_users");
        new DateTimeOffset(loginAt, TimeSpan.Zero).ShouldBe(harness.Time.GetUtcNow());
    }

    [DockerFact]
    public async Task CheckPassword_WrongUnknownAndInactive_AllGiveInvalidCredentials()
    {
        var (harness, connectionString) = await StartAsync();
        await using var _ = harness;
        await CreateAsync(harness, "ann@example.com");
        await CreateAsync(harness, "off@example.com");
        await Sql.ExecuteAsync(connectionString, "UPDATE identity.asp_net_users SET is_active = false WHERE user_name = 'off@example.com'");

        var wrong = await CheckAsync(harness, "ann@example.com", "wrong password!!");
        var unknown = await CheckAsync(harness, "nobody@example.com", Password);
        var inactive = await CheckAsync(harness, "off@example.com", Password);

        foreach (var result in new[] { wrong, unknown, inactive })
        {
            result.Error!.Code.ShouldBe("auth.invalid_credentials");
            result.Error.Type.ShouldBe(ErrorType.Unauthorized);
        }
    }

    [DockerFact]
    public async Task CheckPassword_FiveFailures_LockTheAccountEvenForTheRightPassword()
    {
        var (harness, _) = await StartAsync();
        await using var _ = harness;
        await CreateAsync(harness);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            (await CheckAsync(harness, "ann@example.com", "wrong password!!")).Error!.Code.ShouldBe("auth.invalid_credentials");
        }

        var locked = await CheckAsync(harness, "ann@example.com", Password);

        locked.Error!.Code.ShouldBe("auth.locked_out");
    }

    [DockerFact]
    public async Task CheckPassword_FourFailuresThenSuccess_ResetsTheCounter()
    {
        var (harness, connectionString) = await StartAsync();
        await using var _ = harness;
        await CreateAsync(harness);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            await CheckAsync(harness, "ann@example.com", "wrong password!!");
        }

        (await CheckAsync(harness, "ann@example.com", Password)).IsSuccess.ShouldBeTrue();
        (await Sql.ScalarAsync<int>(connectionString, "SELECT access_failed_count FROM identity.asp_net_users")).ShouldBe(0);
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            await CheckAsync(harness, "ann@example.com", "wrong password!!");
        }

        (await CheckAsync(harness, "ann@example.com", Password)).IsSuccess.ShouldBeTrue();
    }

    [DockerFact]
    public async Task CheckPassword_FailedAttempts_ArePersistedWithoutATransaction()
    {
        var (harness, connectionString) = await StartAsync();
        await using var _ = harness;
        await CreateAsync(harness);

        await CheckAsync(harness, "ann@example.com", "wrong password!!");
        await CheckAsync(harness, "ann@example.com", "wrong password!!");

        (await Sql.ScalarAsync<int>(connectionString, "SELECT access_failed_count FROM identity.asp_net_users")).ShouldBe(2);
    }

    [DockerFact]
    public async Task FindById_ReturnsTheUserOrNull()
    {
        var (harness, _) = await StartAsync();
        await using var _ = harness;
        var created = await CreateAsync(harness);

        await using var scope = harness.NewScope();
        var identity = scope.ServiceProvider.GetRequiredService<IIdentityService>();

        (await identity.FindByIdAsync(created.Value.Id, TestContext.Current.CancellationToken))!.DisplayName.ShouldBe("Ann");
        (await identity.FindByIdAsync(Guid.NewGuid(), TestContext.Current.CancellationToken)).ShouldBeNull();
    }
}
