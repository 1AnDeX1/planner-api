using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Forecasting.Anthropic;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;
using WireMock;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Util;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>The application with a key for the concept service, which is imitated by a WireMock server (the real service is never reached).</summary>
public sealed class ClaudeApiFactory : SyncApiFactory
{
    public const string Key = "sk-ant-test-9f8e7d6c5b4a-NOT-A-REAL-KEY";

    private readonly string _baseUrl;

    public ClaudeApiFactory(string baseUrl)
        : base(null)
    {
        _baseUrl = baseUrl;
    }

    protected override IReadOnlyDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Anthropic:ApiKey"] = Key,
        ["Anthropic:BaseUrl"] = _baseUrl,
        ["Anthropic:MaxRetries"] = "0",
        ["Anthropic:BatchSize"] = "20",
    };
}

/// <summary>
/// Plan 14, stage C, end to end and without a network: the project switches to <c>claude</c>, the job extracts the concepts of DEMO from the imitated
/// service, a forecast compares by concepts, a recalculation does not ask again, a service that is down makes the forecast fall back to words, and the key is
/// nowhere in what the application says.
/// </summary>
[Collection("claude-mode")]
[Trait("UC", "UC-02")]
public sealed class ClaudeModeApiTests : IAsyncLifetime
{
    private readonly WireMockServer _server = WireMockServer.Start();
    private ClaudeApiFactory _factory = null!;
    private SyncWorld _world = null!;
    private int _requests;
    private bool _down;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // The service answers every task of a request with the first two words of its title as the concepts.
        _server.Given(Request.Create().WithPath("/v1/messages").UsingPost()).RespondWith(Response.Create().WithCallback(request =>
        {
            Interlocked.Increment(ref _requests);
            if (_down)
            {
                return new ResponseMessage { StatusCode = 503 };
            }

            using var body = JsonDocument.Parse(request.Body!);
            using var tasks = JsonDocument.Parse(body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!);
            var answer = tasks.RootElement.EnumerateArray().Select(task => new
            {
                id = task.GetProperty("id").GetString(),
                concepts = task.GetProperty("title").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(word => word.ToLowerInvariant()).ToArray(),
            });
            var message = JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(answer) } } });
            return new ResponseMessage
            {
                StatusCode = 200,
                BodyData = new BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = message },
                Headers = new Dictionary<string, WireMock.Types.WireMockList<string>> { ["content-type"] = new("application/json") },
            };
        }));

        _factory = new ClaudeApiFactory(_server.Url!);
        _world = await SyncWorld.SetUpAsync(_factory, "DEMO");
        await _world.StartSyncAcceptedAsync("full");
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        _server.Dispose();
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
        => SyncWorld.SendAsync(_world.Client, method, $"/api/v1/projects/{_world.ProjectId}{path}", _world.Token, body);

    private static async Task<JsonDocument> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(expected, text);
        return JsonDocument.Parse(text);
    }

    private async Task RunTheJobAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ExtractConceptsJob>().RunAsync(_world.ProjectId, Ct);
    }

    private static readonly object ForecastBody = new
    {
        title = "Export download csv archive dump",
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        userEstimateMinutes = 300,
    };

    [DockerFact]
    public async Task TheWholePath_SwitchExtractForecastRecalculate()
    {
        // The server has a key, so the mode is on offer.
        using (var meta = await JsonAsync(await SyncWorld.SendAsync(_world.Client, HttpMethod.Get, "/api/v1/meta", null), HttpStatusCode.OK))
        {
            meta.RootElement.GetProperty("availableTextModes").EnumerateArray().Select(m => m.GetString()).ShouldBe(["words", "claude"]);
        }

        // Before the switch: nothing is extracted, and nothing was sent.
        using (var unchanged = await JsonAsync(await SendAsync(HttpMethod.Get, "/forecast-parameters"), HttpStatusCode.OK))
        {
            unchanged.RootElement.GetProperty("textIndex").GetProperty("extracted").GetInt32().ShouldBe(0);
            unchanged.RootElement.GetProperty("availableTextModes").EnumerateArray().Select(m => m.GetString()).ShouldBe(["words", "claude"]);
        }

        _requests.ShouldBe(0, "nothing leaves the system while the mode is words");

        // A forecast now is made by words and does not touch the service.
        using (var words = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody), HttpStatusCode.Created))
        {
            words.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("words");
        }

        _requests.ShouldBe(0);

        // The switch is a team lead's explicit act.
        using (var patched = await JsonAsync(await SendAsync(HttpMethod.Patch, "/forecast-parameters", new { textMode = "claude" }), HttpStatusCode.OK))
        {
            patched.RootElement.GetProperty("textMode").GetString().ShouldBe("claude");
        }

        // Until the history has its concepts, a forecast falls back to words and says so, without asking the service for the new issue.
        using (var early = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody), HttpStatusCode.Created))
        {
            early.RootElement.GetProperty("textMode").GetProperty("requested").GetString().ShouldBe("claude");
            early.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("words");
            early.RootElement.GetProperty("textMode").GetProperty("fallbackReason").GetString().ShouldBe("indexIncomplete");
        }

        _requests.ShouldBe(0);

        // The job extracts the concepts of the usable history: in batches of 20, 640 issues.
        await RunTheJobAsync();
        using (var after = await JsonAsync(await SendAsync(HttpMethod.Get, "/forecast-parameters"), HttpStatusCode.OK))
        {
            var index = after.RootElement.GetProperty("textIndex");
            index.GetProperty("mode").GetString().ShouldBe("claude");
            index.GetProperty("extracted").GetInt32().ShouldBe(index.GetProperty("eligible").GetInt32());
            index.GetProperty("eligible").GetInt32().ShouldBe(Truth.Eligible("DEMO").Count);
        }

        _requests.ShouldBe((Truth.Eligible("DEMO").Count + 19) / 20);

        // A forecast compares by concepts: one request for the new issue, and its concepts are kept with the forecast.
        var before = _requests;
        using var created = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody), HttpStatusCode.Created);
        var root = created.RootElement;
        _requests.ShouldBe(before + 1);
        root.GetProperty("status").GetString().ShouldBe("ok");
        root.GetProperty("textMode").GetProperty("requested").GetString().ShouldBe("claude");
        root.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("claude");
        root.GetProperty("textMode").GetProperty("fallbackReason").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("analogs").GetArrayLength().ShouldBeGreaterThan(0);
        var id = root.GetProperty("id").GetGuid();

        // A recalculation uses the stored concepts: no new request.
        var analog = root.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();
        using var recalculated = await JsonAsync(
            await SendAsync(HttpMethod.Post, $"/forecasts/{id}/recalculate", new { excluded = new[] { new { issueId = analog, reason = "anomaly", note = (string?)null } }, userEstimateMinutes = 200 }),
            HttpStatusCode.OK);
        _requests.ShouldBe(before + 1, "the concepts of the new issue are stored with the forecast");
        recalculated.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("claude");
        recalculated.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);

        // The service goes down: the next forecast is made by words, with the reason, and is still a forecast.
        _down = true;
        using var fallback = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody), HttpStatusCode.Created);
        fallback.RootElement.GetProperty("status").GetString().ShouldBe("ok");
        fallback.RootElement.GetProperty("textMode").GetProperty("requested").GetString().ShouldBe("claude");
        fallback.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("words");
        fallback.RootElement.GetProperty("textMode").GetProperty("fallbackReason").GetString().ShouldBe("apiUnavailable");
    }

    [DockerFact]
    [Trait("Plan", "20")]
    public async Task TheFinalVariant_HasItsOwnConcepts_AndItsOwnCompleteness()
    {
        using (await JsonAsync(await SendAsync(HttpMethod.Patch, "/forecast-parameters", new { textMode = "claude" }), HttpStatusCode.OK))
        {
        }

        await RunTheJobAsync();

        // DEMO's current texts are those of creation: the final features got copies, so the number of requests is that of one variant.
        var eligible = Truth.Eligible("DEMO").Count;
        _requests.ShouldBe((eligible + 19) / 20);

        var final = new { title = "Export download csv archive dump", issueType = "story", components = new[] { "export" }, labels = new[] { "export", "files" }, confidentInTask = true };
        using (var confident = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", final), HttpStatusCode.Created))
        {
            confident.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("claude");
        }

        // A tenth of the final features loses its concepts: that variant is incomplete, the one at creation is not.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var lost = eligible / 10;
            await db.Database.ExecuteSqlAsync(
                $"""
                UPDATE planner.issue_features_final SET concepts = NULL, concepts_version = NULL, concepts_built_at = NULL
                WHERE issue_id IN (SELECT id FROM planner.issue WHERE project_id = {_world.ProjectId} AND is_eligible ORDER BY id LIMIT {lost})
                """,
                Ct);
            var project = await db.Projects.SingleAsync(p => p.Id == _world.ProjectId, Ct);
            project.BumpIndexVersion(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
        }

        using (var confident = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", final), HttpStatusCode.Created))
        {
            confident.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("words");
            confident.RootElement.GetProperty("textMode").GetProperty("fallbackReason").GetString().ShouldBe("indexIncomplete");
        }

        using (var raw = await JsonAsync(await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody), HttpStatusCode.Created))
        {
            raw.RootElement.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("claude");
        }
    }

    [DockerFact]
    public async Task TheKey_IsNowhereInWhatTheApplicationSays()
    {
        var mark = _factory.Logs.Mark();
        var bodies = new List<string>();

        bodies.Add(await (await SyncWorld.SendAsync(_world.Client, HttpMethod.Get, "/api/v1/meta", null)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SendAsync(HttpMethod.Get, "/forecast-parameters")).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SendAsync(HttpMethod.Patch, "/forecast-parameters", new { textMode = "claude" })).Content.ReadAsStringAsync(Ct));
        await RunTheJobAsync();
        bodies.Add(await (await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody)).Content.ReadAsStringAsync(Ct));
        _down = true;
        bodies.Add(await (await SendAsync(HttpMethod.Post, "/forecasts", ForecastBody)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SendAsync(HttpMethod.Get, "/audit?pageSize=100")).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SendAsync(HttpMethod.Get, string.Empty)).Content.ReadAsStringAsync(Ct));

        bodies.ShouldAllBe(body => !body.Contains(ClaudeApiFactory.Key, StringComparison.Ordinal), "the key is in no response");
        _factory.Logs.EventsSince(mark).ShouldNotContainSecrets(("anthropic key", ClaudeApiFactory.Key), ("title", "Export download csv archive dump"));
    }
}
