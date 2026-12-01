using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Hardening;

/// <summary>The environment Production with a configuration that passes the checks. It needs no database to start.</summary>
public class ProductionApiFactory : PlannerApiFactory
{
    private static readonly string KeysDirectory = Path.Combine(Path.GetTempPath(), "planner-api-tests-prod-keys-" + Guid.NewGuid().ToString("N"));

    protected override string EnvironmentName => "Production";

    protected virtual bool EnableFakeTracker => false;

    protected override IReadOnlyDictionary<string, string?> Overrides
    {
        get
        {
            Directory.CreateDirectory(KeysDirectory);
            return new Dictionary<string, string?>
            {
                ["Auth:Jwt:SigningKey"] = "production-like-signing-key-0123456789-abcdef-xyz",
                ["Auth:SecureCookies"] = "true",
                ["Seed:Demo"] = "false",
                ["Cors:AllowedOrigins:0"] = "https://planner.example",
                ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Database=none;Username=planner;Password=an-actual-secret;Timeout=1;Command Timeout=1",
                ["DataProtection:KeysPath"] = KeysDirectory,
                ["Trackers:EnableFake"] = EnableFakeTracker ? "true" : "false",
            };
        }
    }
}

/// <summary>Production with the demo tracker on: only a warning.</summary>
public sealed class ProductionWithFakeTrackerApiFactory : ProductionApiFactory
{
    protected override bool EnableFakeTracker => true;
}

/// <summary>Production with everything the checks forbid, at once.</summary>
public sealed class UnsafeProductionApiFactory : PlannerApiFactory
{
    protected override string EnvironmentName => "Production";

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Auth:Jwt:SigningKey"] = ProductionConfigValidator.DevelopmentSigningKey,
        ["Auth:SecureCookies"] = "false",
        ["Seed:Demo"] = "true",
        ["Seed:Password"] = "demo-password-for-tests-only",
        ["Cors:AllowedOrigins:0"] = "*",
        ["ConnectionStrings:Postgres"] = "Host=db;Database=planner;Username=planner;Password=planner_dev_password",
        ["DataProtection:KeysPath"] = Path.Combine(Path.GetTempPath(), "planner-api-tests-no-such-folder-" + Guid.NewGuid().ToString("N")),
        ["ForwardedHeaders:Enabled"] = "true",
    };
}

public class SecurityHeadersAndLimitsTests : IClassFixture<PlannerApiFactory>
{
    private readonly PlannerApiFactory _factory;

    public SecurityHeadersAndLimitsTests(PlannerApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void ShouldHaveSecurityHeaders(HttpResponseMessage response)
    {
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
        response.Headers.GetValues("X-Frame-Options").ShouldBe(["DENY"]);
        response.Headers.GetValues("Cross-Origin-Resource-Policy").ShouldBe(["same-site"]);
        response.Headers.Contains("Server").ShouldBeFalse();
    }

    [Theory]
    [InlineData("/api/v1/system/ping", 200)]
    [InlineData("/api/v1/me", 401)]
    [InlineData("/api/v1/test-errors/fail/NotFound", 404)]
    [InlineData("/health/live", 200)]
    [InlineData("/api/v1/test-errors/throw", 500)]
    public async Task EveryAnswer_CarriesTheSecurityHeaders_ErrorsIncluded(string path, int status)
    {
        var response = await _factory.CreateClient().GetAsync(path, Ct);

        ((int)response.StatusCode).ShouldBe(status);
        ShouldHaveSecurityHeaders(response);
    }

    [Theory]
    [InlineData("/api/v1/me", true)]
    [InlineData("/api/v1/me/accuracy", true)]
    [InlineData("/api/v1/me/tracker-links/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d", true)]
    [InlineData("/api/v1/auth/login", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/forecasts", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/forecasts/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/recalculate", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/tracker-links", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/backlog", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/trust", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/analytics/estimation", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/overview", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/forecasts/export", true)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d", false)]
    [InlineData("/api/v1/projects", false)]
    [InlineData("/api/v1/meta", false)]
    [InlineData("/api/v1/system/ping", false)]
    [InlineData("/api/v1/projects/3f2c9a64-1a5e-4a8b-9a0e-0d3f6a1b2c3d/members", false)]
    [InlineData("/api/v1/metadata", false)]
    public void IsPersonal_FollowsThePlan(string path, bool personal)
        => SecurityHeadersMiddleware.IsPersonal(new PathString(path)).ShouldBe(personal);

    [Fact]
    public async Task PersonalAnswers_AreNotStored_OthersAreNot_Marked()
    {
        var client = _factory.CreateClient();

        var personal = await client.GetAsync("/api/v1/me", Ct);
        personal.Headers.CacheControl!.NoStore.ShouldBeTrue("the refusal of a personal endpoint is not to be cached either");

        var ordinary = await client.GetAsync("/api/v1/system/ping", Ct);
        ordinary.Headers.CacheControl.ShouldBeNull();
    }

    private static StringContent Json(int bytes) => new StringContent(new string('a', bytes), Encoding.UTF8, "application/json");

    [Fact]
    public async Task CreateForecast_ABodyOf300KB_Gets413WithTheCode_BeforeAnythingIsRead()
    {
        var response = await _factory.CreateClient().PostAsync($"/api/v1/projects/{Guid.NewGuid()}/forecasts", Json(300 * 1024), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("request.too_large");
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrEmpty();
        ShouldHaveSecurityHeaders(response);
    }

    [Fact]
    public async Task CreateForecast_ABodyOf200KB_IsNotTooLarge()
    {
        var response = await _factory.CreateClient().PostAsync($"/api/v1/projects/{Guid.NewGuid()}/forecasts", Json(200 * 1024), Ct);

        // Not signed in, so 401: the body was not what stopped it.
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task OtherEndpoints_AcceptUpTo1024KB_AndRefuseMore()
    {
        var client = _factory.CreateClient();

        (await client.PostAsync("/api/v1/auth/login", Json(1000 * 1024), Ct)).StatusCode.ShouldNotBe(HttpStatusCode.RequestEntityTooLarge);

        var refused = await client.PostAsync("/api/v1/auth/login", Json(1100 * 1024), Ct);
        refused.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        using var problem = await refused.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("request.too_large");
    }
}

public class ProductionHostTests
    : IClassFixture<ProductionApiFactory>, IClassFixture<ProductionWithFakeTrackerApiFactory>
{
    private readonly ProductionApiFactory _production;
    private readonly ProductionWithFakeTrackerApiFactory _withFakeTracker;

    public ProductionHostTests(
        ProductionApiFactory production,
        ProductionWithFakeTrackerApiFactory withFakeTracker)
    {
        _production = production;
        _withFakeTracker = withFakeTracker;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AValidProductionConfiguration_Starts_AndAnswers()
    {
        var response = await _production.CreateClient().GetAsync("/api/v1/system/ping", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OpenApiAndSwaggerAreNotPublished_InProduction()
    {
        var client = _production.CreateClient();

        // Nothing is mapped there; to an anonymous caller the fallback policy answers 401 before a 404 could, which discloses nothing either.
        foreach (var path in new[] { "/openapi/planner.v1.json", "/swagger", "/swagger/index.html" })
        {
            (await client.GetAsync(path, Ct)).IsSuccessStatusCode.ShouldBeFalse(path);
        }
    }

    [Fact]
    public async Task Hsts_IsSentOverHttps_InProduction_ButNotOverHttp()
    {
        var https = _production.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://planner.example") });
        var http = _production.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://planner.example") });

        (await https.GetAsync("/api/v1/system/ping", Ct)).Headers.Contains("Strict-Transport-Security").ShouldBeTrue();
        (await http.GetAsync("/api/v1/system/ping", Ct)).Headers.Contains("Strict-Transport-Security").ShouldBeFalse();
    }

    [Fact]
    public async Task Hsts_IsNotSentInDevelopment()
    {
        await using var development = new PlannerApiFactory();
        var client = development.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://planner.example") });

        (await client.GetAsync("/api/v1/system/ping", Ct)).Headers.Contains("Strict-Transport-Security").ShouldBeFalse();
    }

    [Fact]
    public async Task TheDemoTracker_InProduction_IsOnlyAWarning()
    {
        var mark = _withFakeTracker.Logs.Mark();

        var response = await _withFakeTracker.CreateClient().GetAsync("/api/v1/system/ping", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        _withFakeTracker.Logs.EventsSince(mark).ShouldContain(
            logEvent => logEvent.Level == Serilog.Events.LogEventLevel.Warning && logEvent.Rendered.Contains("Trackers:EnableFake", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnsafeProductionConfiguration_RefusesToStart_AndNamesEveryProblem()
    {
        using var unsafeHost = new UnsafeProductionApiFactory();

        var thrown = Should.Throw<Exception>(() => unsafeHost.CreateClient());

        var text = string.Join(" | ", Chain(thrown).Select(exception => exception.Message));
        foreach (var key in new[]
                 {
                     "Auth:Jwt:SigningKey", "Auth:SecureCookies", "Seed:Demo", "Cors:AllowedOrigins", "ConnectionStrings:Postgres",
                     "DataProtection:KeysPath", "ForwardedHeaders:KnownProxies",
                 })
        {
            text.ShouldContain(key, Case.Sensitive);
        }
    }

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }
}
