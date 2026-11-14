using System.Text.Json.Nodes;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 08, test 11: retries, the pause Jira asks for, and the limit of concurrent requests. Pauses are counted on a test clock.</summary>
public class ResilienceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WireMock.ResponseMessage Ok() => JiraDatasetServer.Json(200, Fixtures.Json("myself.json"));

    private static WireMock.ResponseMessage Status(int status, string? retryAfter = null)
        => JiraDatasetServer.Json(status, new JsonObject(), retryAfter is null ? [] : [("Retry-After", retryAfter)]);

    [Fact]
    public async Task TooManyRequests_WithRetryAfter_IsRepeatedAfterThatPause_AndSucceeds()
    {
        using var stub = new StubJira().WithConnectionBasics().OnSequence("GET", "/rest/api/3/myself", () => Status(429, "3"), Ok);
        using var harness = Harness.Create(fakeTime: true);
        var started = harness.Time!.GetUtcNow();
        await using var pump = FakeTimePump.Start(harness.Time!, TimeSpan.FromMilliseconds(500));

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        stub.Count("GET", "/rest/api/3/myself").ShouldBe(2);
        (harness.Time.GetUtcNow() - started).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(3), "the pause is the one Jira asked for, counted on the test clock");
    }

    [Fact]
    public async Task RetryAfter_AsADate_IsHonouredToo()
    {
        using var harness = Harness.Create(fakeTime: true);
        using var stub = new StubJira().WithConnectionBasics().OnSequence(
            "GET",
            "/rest/api/3/myself",
            () => JiraDatasetServer.Json(429, new JsonObject(), ("Retry-After", harness.Time!.GetUtcNow().AddSeconds(5).ToString("r", System.Globalization.CultureInfo.InvariantCulture))),
            Ok);
        var started = harness.Time!.GetUtcNow();
        await using var pump = FakeTimePump.Start(harness.Time!, TimeSpan.FromMilliseconds(500));

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        (harness.Time.GetUtcNow() - started).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task WhenTheRetriesRunOut_TheAnswerIsRateLimited_AfterFourAttempts()
    {
        using var stub = new StubJira().OnSequence("GET", "/rest/api/3/myself", () => Status(429, "0"));
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.Error!.Code.ShouldBe("tracker.rate_limited");
        stub.Count("GET", "/rest/api/3/myself").ShouldBe(4);
    }

    [Theory]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task ServiceErrors_AreRepeated_UntilItWorks(int status)
    {
        using var stub = new StubJira().WithConnectionBasics().OnSequence("GET", "/rest/api/3/myself", () => Status(status, "0"), () => Status(status, "0"), Ok);
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        stub.Count("GET", "/rest/api/3/myself").ShouldBe(3);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task OtherFailures_AreNotRepeated(int status)
    {
        using var stub = new StubJira().OnSequence("GET", "/rest/api/3/myself", () => Status(status));
        using var harness = Harness.Create();

        await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        stub.Count("GET", "/rest/api/3/myself").ShouldBe(1);
    }

    [Fact]
    public async Task WithoutRetryAfter_ThePauseGrowsFromHalfASecond_NeverBeyondThirty()
    {
        using var stub = new StubJira().WithConnectionBasics().OnSequence("GET", "/rest/api/3/myself", () => Status(503), () => Status(503), () => Status(503), Ok);
        using var harness = Harness.Create(fakeTime: true);
        var started = harness.Time!.GetUtcNow();
        await using var pump = FakeTimePump.Start(harness.Time!, TimeSpan.FromMilliseconds(100));

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var waited = harness.Time.GetUtcNow() - started;
        waited.ShouldBeGreaterThan(TimeSpan.FromSeconds(1.5), "0.5 s, 1 s, 2 s with jitter add up to some seconds");
        waited.ShouldBeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task AFailureOfTheNetwork_IsRepeated_ThenUnavailable()
    {
        using var harness = Harness.Create(fakeTime: true);
        await using var pump = FakeTimePump.Start(harness.Time!, TimeSpan.FromMilliseconds(500));

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection("http://127.0.0.1:1"), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
        harness.Logs.Records.Count(record => record.Contains("failed (", StringComparison.Ordinal)).ShouldBe(1, "one line per call that ended, none of the answer");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public async Task NeverMoreThanTheLimitOfRequests_AreInFlightAtOnce(int limit)
    {
        var current = 0;
        var highest = 0;
        using var stub = new StubJira().OnAsync("GET", "/rest/api/3/project/search", async _ =>
        {
            var now = Interlocked.Increment(ref current);
            int seen;
            while (now > (seen = Volatile.Read(ref highest)) && Interlocked.CompareExchange(ref highest, now, seen) != seen)
            {
            }

            await Task.Delay(80);
            Interlocked.Decrement(ref current);
            return JiraDatasetServer.Json(200, new JsonObject { ["isLast"] = true, ["values"] = new JsonArray() });
        });
        using var harness = Harness.Create(options => options.MaxConcurrentRequests = limit);
        var connection = Harness.Connection(stub.Url);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => harness.Adapter.ListProjectsAsync(connection, Ct)));

        results.ShouldAllBe(result => result.IsSuccess);
        highest.ShouldBe(limit, "the limit is reached, and never exceeded");
    }

    [Fact]
    public async Task Cancelling_WhileWaitingForJira_Throws()
    {
        using var stub = new StubJira().OnAsync("GET", "/rest/api/3/myself", async _ =>
        {
            await Task.Delay(1500);
            return Ok();
        });
        using var harness = Harness.Create();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        source.CancelAfter(TimeSpan.FromMilliseconds(150));

        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), source.Token));
    }
}
