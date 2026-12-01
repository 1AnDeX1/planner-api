using System.Net;
using System.Net.Http.Json;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Hardening;

public sealed class LowLimitsApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "true",
        ["RateLimiting:ForecastPerMinute"] = "3",
        ["RateLimiting:AdminPerHour"] = "2",
        ["RateLimiting:SprintPreviewPerMinute"] = "2",
    };
}

/// <summary>Limits on, no database: for the checks that do not need one (the limiter answers before any use case runs).</summary>
public sealed class TinyLimitsApiFactory : PlannerApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "true",
        ["RateLimiting:AuthPerMinute"] = "3",
        ["RateLimiting:DefaultPerMinute"] = "2",
    };
}

public sealed class LimitsOffApiFactory : PlannerApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "false",
        ["RateLimiting:AuthPerMinute"] = "1",
        ["RateLimiting:DefaultPerMinute"] = "1",
    };
}

/// <summary>Behind a proxy that is trusted: the address of the client is the one in <c>X-Forwarded-For</c>.</summary>
public sealed class TrustedProxyApiFactory : PlannerApiFactory
{
    protected override string? RemoteAddress => "10.0.0.1";

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "true",
        ["RateLimiting:AuthPerMinute"] = "3",
        ["ForwardedHeaders:Enabled"] = "true",
        ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1",
    };
}

/// <summary>The header arrives from an address that is not a listed proxy: it must be ignored.</summary>
public sealed class UntrustedProxyApiFactory : PlannerApiFactory
{
    protected override string? RemoteAddress => "10.0.0.9";

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "true",
        ["RateLimiting:AuthPerMinute"] = "3",
        ["ForwardedHeaders:Enabled"] = "true",
        ["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1",
    };
}

/// <summary>Forwarded headers are off (the default): a client can write anything in <c>X-Forwarded-For</c>.</summary>
public sealed class NoProxyApiFactory : PlannerApiFactory
{
    protected override string? RemoteAddress => "10.0.0.9";

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "true",
        ["RateLimiting:AuthPerMinute"] = "3",
    };
}

/// <summary>A database-backed application with the limits as shipped (nothing lowered), for the test of the production default.</summary>
public sealed class DefaultLimitsApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["RateLimiting:Enabled"] = "true" };
}

public class RateLimitingTests
    : IClassFixture<LowLimitsApiFactory>, IClassFixture<TinyLimitsApiFactory>, IClassFixture<LimitsOffApiFactory>,
        IClassFixture<TrustedProxyApiFactory>, IClassFixture<UntrustedProxyApiFactory>, IClassFixture<NoProxyApiFactory>,
        IClassFixture<DefaultLimitsApiFactory>
{
    private readonly LowLimitsApiFactory _low;
    private readonly TinyLimitsApiFactory _tiny;
    private readonly LimitsOffApiFactory _off;
    private readonly TrustedProxyApiFactory _trusted;
    private readonly UntrustedProxyApiFactory _untrusted;
    private readonly NoProxyApiFactory _noProxy;
    private readonly DefaultLimitsApiFactory _defaults;

    public RateLimitingTests(
        LowLimitsApiFactory low,
        TinyLimitsApiFactory tiny,
        LimitsOffApiFactory off,
        TrustedProxyApiFactory trusted,
        UntrustedProxyApiFactory untrusted,
        NoProxyApiFactory noProxy,
        DefaultLimitsApiFactory defaults)
    {
        _low = low;
        _tiny = tiny;
        _off = off;
        _trusted = trusted;
        _untrusted = untrusted;
        _noProxy = noProxy;
        _defaults = defaults;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string? forwardedFor = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return client.SendAsync(request, Ct);
    }

    [DockerFact]
    public async Task Login_TheEleventhRequestInAMinuteFromOneAddress_Gets429WithRetryAfterAndTheCode()
    {
        // The limits as shipped: 10 a minute.
        var client = _defaults.CreateClient();

        for (var i = 1; i <= 10; i++)
        {
            var allowed = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = "wrong password" }, Ct);
            allowed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"request {i} is within the limit");
        }

        var limited = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.com", password = "wrong password" }, Ct);

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.TryGetValues("Retry-After", out var retryAfter).ShouldBeTrue();
        int.Parse(retryAfter!.Single(), System.Globalization.CultureInfo.InvariantCulture).ShouldBeInRange(1, 60);
        limited.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var problem = await limited.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("rate.limited");
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrEmpty();
        limited.Headers.Contains("X-Content-Type-Options").ShouldBeTrue("a refusal carries the security headers too");
    }

    [DockerFact]
    public async Task ForecastLimit_IsPerUser_AnotherUserIsNotBlocked()
    {
        var client = _low.CreateClient();
        var ann = await client.RegisterAsync();
        var bob = await client.RegisterAsync();
        var url = $"/api/v1/projects/{Guid.NewGuid()}/issues/search?q=ab";

        // The project does not exist, which is all the same to the limiter: what counts is who asks.
        for (var i = 1; i <= 3; i++)
        {
            (await client.GetAsync(url, ann.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound, $"request {i} of Ann");
        }

        (await client.GetAsync(url, ann.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await client.GetAsync(url, bob.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "Bob has an allowance of his own");
    }

    [DockerFact]
    [Trait("UC", "UC-12")]
    public async Task BacklogEndpoints_ShareTheForecastLimitOfTheUser()
    {
        var client = _low.CreateClient();
        var user = await client.RegisterAsync();
        var project = $"/api/v1/projects/{Guid.NewGuid()}";

        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body)
        {
            var request = new HttpRequestMessage(method, project + path) { Content = body is null ? null : JsonContent.Create(body) };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", user.AccessToken);
            return await client.SendAsync(request, Ct);
        }

        // The project does not exist; the limiter does not care. The limit of this application is 3.
        (await SendAsync(HttpMethod.Get, "/backlog", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "/forecasts/from-backlog", new { externalKey = "DEMO-1" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SendAsync(HttpMethod.Post, "/forecasts/from-backlog/batch", new { externalKeys = new List<string> { "DEMO-1" } })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var limited = await SendAsync(HttpMethod.Get, "/backlog", null);

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        using var problem = await limited.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("rate.limited");
    }

    [DockerFact]
    [Trait("Plan", "16")]
    public async Task SprintPreviewLimit_IsItsOwn_AndPerUser()
    {
        var client = _low.CreateClient();
        var ann = await client.RegisterAsync();
        var bob = await client.RegisterAsync();
        var url = $"/api/v1/projects/{Guid.NewGuid()}/sprint-plans/preview";

        async Task<HttpStatusCode> PreviewAsync(string token)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new { capacityMinutes = 100, forecastIds = new[] { Guid.NewGuid() } }),
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return (await client.SendAsync(request, Ct)).StatusCode;
        }

        // The project does not exist; the limiter does not care. The limit of previews is 2 in this application, that of forecasts 3.
        (await PreviewAsync(ann.AccessToken)).ShouldBe(HttpStatusCode.NotFound);
        (await PreviewAsync(ann.AccessToken)).ShouldBe(HttpStatusCode.NotFound);
        (await PreviewAsync(ann.AccessToken)).ShouldBe(HttpStatusCode.TooManyRequests);
        (await PreviewAsync(bob.AccessToken)).ShouldBe(HttpStatusCode.NotFound, "Bob has an allowance of his own");
    }

    [DockerFact]
    public async Task AddMemberLimit_IsPerHourAndPerUser()
    {
        var client = _low.CreateClient();
        var ann = await client.RegisterAsync();
        var projectId = Guid.NewGuid();

        async Task<HttpStatusCode> AddAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{projectId}/members")
            {
                Content = JsonContent.Create(new { email = "someone@example.com", role = "developer" }),
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ann.AccessToken);
            return (await client.SendAsync(request, Ct)).StatusCode;
        }

        (await AddAsync()).ShouldNotBe(HttpStatusCode.TooManyRequests);
        (await AddAsync()).ShouldNotBe(HttpStatusCode.TooManyRequests);
        (await AddAsync()).ShouldBe(HttpStatusCode.TooManyRequests, "the limit of the hour is 2 in this test");
    }

    [Fact]
    public async Task Disabled_LimitsDoNotApply()
    {
        var client = _off.CreateClient();

        for (var i = 0; i < 6; i++)
        {
            (await RefreshAsync(client)).StatusCode.ShouldNotBe(HttpStatusCode.TooManyRequests);
            (await client.GetAsync("/api/v1/system/ping", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task HealthProbesAndTheOpenApiFile_AreNeverLimited()
    {
        var client = _tiny.CreateClient();

        // The global limit of this application is 2 a minute: the third ordinary request is refused ...
        (await client.GetAsync("/api/v1/system/ping", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/system/ping", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/system/ping", Ct)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        // ... and the probes of the orchestrator and the contract file are not.
        for (var i = 0; i < 10; i++)
        {
            (await client.GetAsync("/health/live", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await client.GetAsync("/openapi/planner.v1.json", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task WithoutForwardedHeaders_AForgedXForwardedFor_DoesNotChangeTheClient()
    {
        var client = _noProxy.CreateClient();

        for (var i = 1; i <= 3; i++)
        {
            (await RefreshAsync(client, forwardedFor: $"203.0.113.{i}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"request {i}");
        }

        (await RefreshAsync(client, forwardedFor: "203.0.113.99")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, "a new address in the header is still the same client");
    }

    [Fact]
    public async Task ForwardedHeadersFromAnUnknownProxy_AreIgnored()
    {
        var client = _untrusted.CreateClient();

        for (var i = 1; i <= 3; i++)
        {
            (await RefreshAsync(client, forwardedFor: $"203.0.113.{i}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await RefreshAsync(client, forwardedFor: "203.0.113.99")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task ForwardedHeadersFromAKnownProxy_NameTheClient()
    {
        var client = _trusted.CreateClient();

        // Three requests from one client use up its allowance ...
        for (var i = 1; i <= 3; i++)
        {
            (await RefreshAsync(client, forwardedFor: "203.0.113.7")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        (await RefreshAsync(client, forwardedFor: "203.0.113.7")).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        // ... and another client behind the same proxy has its own.
        (await RefreshAsync(client, forwardedFor: "203.0.113.8")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
