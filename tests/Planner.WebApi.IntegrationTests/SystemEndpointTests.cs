using System.Net;
using System.Text.Json;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

public class SystemEndpointTests : IClassFixture<PlannerApiFactory>
{
    private const string CorrelationHeader = "X-Correlation-Id";

    public SystemEndpointTests(PlannerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    private readonly HttpClient _client;

    [Fact]
    public async Task Ping_Anonymous_Returns200WithStatusOkAndUtcTime()
    {
        var response = await _client.GetAsync("/api/v1/system/ping", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/json");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        json.RootElement.GetProperty("status").GetString().ShouldBe("ok");
        json.RootElement.GetProperty("time").GetString().ShouldEndWith("Z");
    }

    [Fact]
    public async Task Ping_WithoutCorrelationHeader_GeneratesOne()
    {
        var response = await _client.GetAsync("/api/v1/system/ping", TestContext.Current.CancellationToken);

        response.Headers.GetValues(CorrelationHeader).Single().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Ping_WithCorrelationHeader_EchoesIt()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/ping");
        request.Headers.Add(CorrelationHeader, "abc-123");

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        response.Headers.GetValues(CorrelationHeader).Single().ShouldBe("abc-123");
    }

    [Fact]
    public async Task Ping_WithUnsafeCorrelationHeader_ReplacesIt()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/ping");
        request.Headers.Add(CorrelationHeader, "bad value with spaces");

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        var echoed = response.Headers.GetValues(CorrelationHeader).Single();
        echoed.ShouldNotBe("bad value with spaces");
        echoed.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task HealthLive_Anonymous_Returns200()
    {
        var response = await _client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
