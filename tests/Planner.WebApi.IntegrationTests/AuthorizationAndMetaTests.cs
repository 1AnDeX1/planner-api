using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

/// <summary>Authentication failures and the public endpoints. Needs no database: nothing here reaches it.</summary>
[Trait("UC", "UC-08")]
public class AuthorizationTests : IClassFixture<PlannerApiFactory>
{
    private static readonly JsonSerializerOptions StrictWeb = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly PlannerApiFactory _factory;

    public AuthorizationTests(PlannerApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Me_WithoutToken_Returns401ProblemWithCodeAndTraceId()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/me", Ct);

        await AssertUnauthorizedAsync(response);
        response.Headers.WwwAuthenticate.ToString().ShouldContain("Bearer");
    }

    [Fact]
    public async Task Me_WithAForgedToken_Returns401()
    {
        var client = _factory.CreateClient();
        var forged = ApiHelpers.ForgeToken(Guid.NewGuid(), key: "a-completely-different-signing-key-0123456789");

        await AssertUnauthorizedAsync(await client.GetAsync("/api/v1/me", forged));
    }

    [Fact]
    public async Task Me_WithAnExpiredToken_Returns401()
    {
        var client = _factory.CreateClient();
        var expired = ApiHelpers.ForgeToken(Guid.NewGuid(), expiresIn: TimeSpan.FromMinutes(-5));

        await AssertUnauthorizedAsync(await client.GetAsync("/api/v1/me", expired));
    }

    [Fact]
    public async Task Me_WithATokenForAnotherAudience_Returns401()
    {
        var client = _factory.CreateClient();
        var token = ApiHelpers.ForgeToken(Guid.NewGuid(), audience: "some-other-app");

        await AssertUnauthorizedAsync(await client.GetAsync("/api/v1/me", token));
    }

    [Fact]
    public async Task Me_WithGarbageInTheAuthorizationHeader_Returns401()
    {
        var client = _factory.CreateClient();

        await AssertUnauthorizedAsync(await client.GetAsync("/api/v1/me", "not.a.jwt"));
    }

    [Fact]
    public async Task EveryNonPublicEndpoint_RequiresSignIn()
    {
        var client = _factory.CreateClient();

        // The test-only controller is public; the real ones (me) are not. An unknown path also falls back to "sign in first".
        (await client.GetAsync("/api/v1/me", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.GetAsync("/api/v1/does-not-exist", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("/api/v1/system/ping")]
    [InlineData("/api/v1/meta")]
    [InlineData("/health/live")]
    public async Task PublicEndpoints_AreReachableWithoutAToken(string path)
    {
        var client = _factory.CreateClient();

        (await client.GetAsync(path, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AuthEndpoints_AreReachableWithoutAToken()
    {
        var client = _factory.CreateClient();

        // They answer with their own errors (validation / credentials), not with 401 from the fallback policy.
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { }, Ct);
        login.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsync("/api/v1/auth/logout", content: null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var refresh = await client.PostAsync("/api/v1/auth/refresh", content: null, Ct);
        using var problem = await refresh.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.invalid_refresh_token");
    }

    // ---- /meta

    [Fact]
    public async Task Meta_Anonymous_ReturnsVersionEngineCalibrationAndTrackers()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/meta", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var meta = await response.ReadJsonAsync();
        meta.RootElement.GetProperty("version").GetString().ShouldStartWith("0.1.0");
        meta.RootElement.GetProperty("engine").GetString().ShouldBe("cluster");
        meta.RootElement.GetProperty("calibration").GetProperty("enabled").GetBoolean().ShouldBeFalse();
        var trackers = meta.RootElement.GetProperty("trackers").EnumerateArray()
            .ToDictionary(t => t.GetProperty("type").GetString()!, t => t.GetProperty("available").GetBoolean());
        trackers.Keys.ShouldBe(["jira", "azureDevOps", "fake"], ignoreOrder: true);
        trackers["jira"].ShouldBeTrue("the Jira adapter is registered by the composition root (plan 08)");
        trackers["azureDevOps"].ShouldBeFalse();
    }

    [Fact]
    public async Task Meta_RegistrationEnabled_FollowsConfiguration()
    {
        using var open = new PlannerApiFactory();
        using var closed = new RegistrationClosedApiFactoryWithoutDatabase();

        using var openMeta = await (await open.CreateClient().GetAsync("/api/v1/meta", Ct)).ReadJsonAsync();
        using var closedMeta = await (await closed.CreateClient().GetAsync("/api/v1/meta", Ct)).ReadJsonAsync();

        openMeta.RootElement.GetProperty("registrationEnabled").GetBoolean().ShouldBeTrue();
        closedMeta.RootElement.GetProperty("registrationEnabled").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Meta_ForecastParameterDefaults_AreTheDomainDefaults()
    {
        var client = _factory.CreateClient();

        using var meta = await (await client.GetAsync("/api/v1/meta", Ct)).ReadJsonAsync();

        var defaults = meta.RootElement.GetProperty("forecastParameterDefaults").Deserialize<ForecastParameters>(StrictWeb);
        defaults.ShouldBe(ForecastParameters.Default);
        meta.RootElement.GetProperty("forecastParameterDefaults").GetProperty("textMode").GetString().ShouldBe("words");
        meta.RootElement.GetProperty("availableTextModes").EnumerateArray().Select(mode => mode.GetString()).ShouldBe(["words"]);
    }

    [Fact]
    public async Task Meta_EnabledFakeTracker_IsAvailable()
    {
        using var withFake = new FakeTrackerEnabledApiFactory();

        using var meta = await (await withFake.CreateClient().GetAsync("/api/v1/meta", Ct)).ReadJsonAsync();

        meta.RootElement.GetProperty("trackers").EnumerateArray()
            .Single(t => t.GetProperty("type").GetString() == "fake").GetProperty("available").GetBoolean().ShouldBeTrue();
    }


    private static async Task AssertUnauthorizedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.unauthorized");
        problem.RootElement.GetProperty("status").GetInt32().ShouldBe(401);
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrEmpty();
    }

    private sealed class RegistrationClosedApiFactoryWithoutDatabase : PlannerApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Auth:AllowRegistration"] = "false" };
    }

    private sealed class FakeTrackerEnabledApiFactory : PlannerApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Trackers:EnableFake"] = "true" };
    }
}

/// <summary>Registration switch, cookie flag and startup behaviour that need a real database.</summary>
[Trait("UC", "UC-08")]
public class DeploymentModeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task Register_WhenRegistrationIsClosed_Returns403()
    {
        using var closed = new RegistrationClosedApiFactory();

        var response = await closed.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = ApiHelpers.NewEmail(), password = ApiHelpers.DefaultPassword, displayName = "Ann" },
            Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.registration_disabled");
    }

    [DockerFact]
    public async Task RefreshCookie_WithSecureCookiesOn_CarriesTheSecureFlag()
    {
        using var secure = new SecureCookiesApiFactory();
        var client = secure.CreateClient(new() { HandleCookies = false });

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = ApiHelpers.NewEmail(), password = ApiHelpers.DefaultPassword, displayName = "Ann" },
            Ct);

        var cookie = response.RefreshSetCookie()!.ToLowerInvariant();
        cookie.ShouldContain("secure");
        cookie.ShouldContain("httponly");
        cookie.ShouldContain("samesite=lax");
        cookie.ShouldContain("path=/api/v1/auth");
    }

    [DockerFact]
    public async Task MigrateOnStartup_CreatesTheSchemaOfABlankDatabase()
    {
        using var factory = new MigrateOnStartupApiFactory();

        var ready = await factory.CreateClient().GetAsync("/health/ready", Ct);

        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var connection = new NpgsqlConnection(factory.BlankDatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'planner' AND table_name = 'project'", connection);
        ((long)(await command.ExecuteScalarAsync(Ct))!).ShouldBe(1);
    }
}
