using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// DEMO and SMALL imported and a developer in DEMO; the scenarios of the backlog share it and use issues of their own, so that the
/// forecast one of them makes is not found by another.
/// </summary>
public sealed class BacklogFixture : IAsyncLifetime
{
    public const string TrackerToken = "demo-backlog-token-8812";

    internal ForecastApiFactory Factory { get; } = new();

    internal SyncWorld Demo { get; private set; } = null!;

    internal SyncWorld Small { get; private set; } = null!;

    internal Registered Developer { get; private set; } = null!;

    internal Registered Stranger { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Demo = await SyncWorld.SetUpAsync(Factory, "DEMO", trackerToken: TrackerToken);
        Small = await SyncWorld.SetUpAsync(Factory, "SMALL");
        await Demo.StartSyncAcceptedAsync("full");
        await Small.StartSyncAcceptedAsync("full");
        Developer = await SyncWorld.AddMemberAsync(Factory, Demo, ProjectRole.Developer);
        Stranger = await Demo.Client.RegisterAsync();
    }

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
}

/// <summary>Plan 17 (UC-12) over HTTP and a real database: the open issues and the forecasts made from them.</summary>
[Trait("UC", "UC-12")]
public class BacklogApiTests : IClassFixture<BacklogFixture>
{
    private readonly BacklogFixture _fixture;

    public BacklogApiTests(BacklogFixture fixture)
    {
        _fixture = fixture;
        _fixture.Factory.ResetScenario();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ForecastApiFactory Factory => _fixture.Factory;

    private SyncWorld Demo => _fixture.Demo;

    private Task<HttpResponseMessage> FromBacklogAsync(string key, string? token = null, bool? confident = null)
        => Demo.SendAsync(HttpMethod.Post, "/forecasts/from-backlog", new { externalKey = key, confidentInTask = confident }, token);

    private static List<string> Keys(JsonDocument backlog)
        => [.. backlog.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("externalKey").GetString()!)];

    private Task<(string? Key, Guid? IssueId, LinkSource Source, Guid? Author)> StoredAsync(Guid forecastId)
        => Factory.QueryAsync(async db =>
        {
            var row = await db.Predictions.AsNoTracking().SingleAsync(p => p.Id == forecastId, Ct);
            return (row.LinkedExternalKey, row.LinkedIssueId, row.LinkedSource, row.CreatedByUserId);
        });

    private Task<int> ForecastCountAsync() => Factory.QueryAsync(db => db.Predictions.CountAsync(Ct));

    // ---- The list ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Backlog_OfDemo_IsTwentyOpenIssuesInRankOrder_FilteredByText_AndByTheActiveSprint()
    {
        using var all = await Demo.GetJsonAsync("/backlog", _fixture.Developer.AccessToken);
        using var sprint = await Demo.GetJsonAsync("/backlog?scope=activeSprint");
        using var text = await Demo.GetJsonAsync("/backlog?text=PASSKEY");
        using var page = await Demo.GetJsonAsync("/backlog?limit=5&offset=5");

        var keys = Keys(all);
        keys.Count.ShouldBe(20);
        keys.ShouldBe(Truth.Project("DEMO").Backlog.Ranking);
        all.RootElement.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        all.RootElement.GetProperty("limit").GetInt32().ShouldBe(50);

        var sprintKeys = Keys(sprint);
        sprintKeys.Count.ShouldBe(12);
        sprintKeys.ShouldBe(keys.Take(12));
        sprint.RootElement.GetProperty("items")[0].GetProperty("sprintName").GetString().ShouldBe("Demo Sprint 12");

        Keys(text).ShouldBe(["DEMO-716"]);
        var passkey = text.RootElement.GetProperty("items")[0];
        passkey.GetProperty("issueType").GetString().ShouldBe("Spike");
        passkey.GetProperty("originalEstimateMinutes").GetInt32().ShouldBe(240);
        passkey.GetProperty("position").GetInt32().ShouldBe(1);

        Keys(page).ShouldBe(keys.Skip(5).Take(5));
        page.RootElement.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
        page.RootElement.GetProperty("items")[0].GetProperty("position").GetInt32().ShouldBe(6);
    }

    [Fact]
    public async Task Backlog_AProjectWithoutSprints_BadParameters_AndTrackerFailures_AreProblems()
    {
        var small = _fixture.Small;
        using var open = await small.GetJsonAsync("/backlog");
        Keys(open).Count.ShouldBe(3);

        await (await small.SendAsync(HttpMethod.Get, "/backlog?scope=activeSprint"))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "backlog.sprint_scope_unsupported");
        await (await Demo.SendAsync(HttpMethod.Get, "/backlog?scope=sprint"))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "scope", "invalid");
        await (await Demo.SendAsync(HttpMethod.Get, "/backlog?limit=101"))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "limit", "out_of_range");
        await (await Demo.SendAsync(HttpMethod.Get, "/backlog?offset=1001"))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "offset", "out_of_range");
        await (await Demo.SendAsync(HttpMethod.Get, "/backlog?text=" + new string('a', 201)))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "text", "too_long");
    }

    [Fact]
    public async Task Backlog_IsReadOnDemand_AndNothingOfItIsStored()
    {
        var issues = await Factory.QueryAsync(db => db.Issues.CountAsync(Ct));
        var forecasts = await ForecastCountAsync();

        using var all = await Demo.GetJsonAsync("/backlog");

        Factory.Adapter.Calls.ShouldBe(1);
        (await Factory.QueryAsync(db => db.Issues.CountAsync(Ct))).ShouldBe(issues);
        (await Factory.QueryAsync(db => db.Issues.AnyAsync(issue => issue.ExternalKey == "DEMO-716", Ct))).ShouldBeFalse();
        (await ForecastCountAsync()).ShouldBe(forecasts);
    }

    [Fact]
    public async Task AStrangerGets404_AndAnonymousGets401_OnEveryEndpoint_AndPersonalAnswersAreNotCached()
    {
        var requests = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, "/backlog", null),
            (HttpMethod.Post, "/forecasts/from-backlog", new { externalKey = "DEMO-716" }),
            (HttpMethod.Post, "/forecasts/from-backlog/batch", new { externalKeys = new[] { "DEMO-716" } }),
        };
        var forecasts = await ForecastCountAsync();

        foreach (var (method, path, body) in requests)
        {
            await (await Demo.SendAsync(method, path, body, _fixture.Stranger.AccessToken))
                .AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
            var anonymous = await SyncWorld.SendAsync(Demo.Client, method, $"/api/v1/projects/{Demo.ProjectId}{path}", null, body);
            anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
            anonymous.Headers.CacheControl!.NoStore.ShouldBeTrue(path);
        }

        // A project of somebody else, asked about by a member of another project.
        await (await _fixture.Small.SendAsync(HttpMethod.Get, "/backlog", null, _fixture.Developer.AccessToken))
            .AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        Factory.Adapter.Calls.ShouldBe(0);
        (await ForecastCountAsync()).ShouldBe(forecasts);
        (await Demo.SendAsync(HttpMethod.Get, "/backlog")).Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    // ---- One forecast -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task FromBacklog_MakesAndLinksTheForecast_ThenReturnsTheSameOne_PrivateToItsAuthor()
    {
        using var backlog = await Demo.GetJsonAsync("/backlog?text=archive");
        var item = backlog.RootElement.GetProperty("items").EnumerateArray().Single(entry => entry.GetProperty("externalKey").GetString() == "DEMO-719");
        var mark = Factory.Logs.Mark();

        var response = await FromBacklogAsync("demo-719", _fixture.Developer.AccessToken);

        using var json = await response.ExpectAsync(HttpStatusCode.Created);
        json.RootElement.GetProperty("reused").GetBoolean().ShouldBeFalse();
        var forecast = json.RootElement.GetProperty("forecast");
        var id = forecast.GetProperty("id").GetGuid();
        response.Headers.Location!.ToString().ShouldEndWith($"/forecasts/{id}");
        forecast.GetProperty("status").GetString().ShouldBe("ok", forecast.GetRawText());
        forecast.GetProperty("linkedExternalKey").GetString().ShouldBe("DEMO-719");
        forecast.GetProperty("linkedSource").GetString().ShouldBe("backlog");
        forecast.GetProperty("actualStatus").GetString().ShouldBe("pending");
        var input = forecast.GetProperty("input");
        input.GetProperty("title").GetString().ShouldBe(item.GetProperty("title").GetString());
        input.GetProperty("userEstimateMinutes").GetInt32().ShouldBe(360);
        input.GetProperty("issueType").GetString().ShouldBe("story");

        (await StoredAsync(id)).ShouldBe(("DEMO-719", null, LinkSource.Backlog, _fixture.Developer.UserId));

        var count = await ForecastCountAsync();
        Factory.Adapter.ResetCounts();
        using var again = await (await FromBacklogAsync("DEMO-719", _fixture.Developer.AccessToken)).ExpectAsync(HttpStatusCode.OK);
        again.RootElement.GetProperty("reused").GetBoolean().ShouldBeTrue();
        again.RootElement.GetProperty("forecast").GetProperty("id").GetGuid().ShouldBe(id);
        Factory.Adapter.Calls.ShouldBe(0);
        (await ForecastCountAsync()).ShouldBe(count);

        // Private: the team lead cannot read it, and asking for the same issue gives the lead a forecast of their own.
        await (await Demo.SendAsync(HttpMethod.Get, $"/forecasts/{id}")).AssertProblemAsync(HttpStatusCode.NotFound, "forecast.not_found");
        using var leads = await (await FromBacklogAsync("DEMO-719")).ExpectAsync(HttpStatusCode.Created);
        leads.RootElement.GetProperty("forecast").GetProperty("id").GetGuid().ShouldNotBe(id);

        // The audit log of the project does not show what was done; the table has the outcome and the key, never a text.
        var audit = await Factory.QueryAsync(async db => await db.AuditLog.AsNoTracking()
            .Where(entry => entry.TargetId == id.ToString()).OrderBy(entry => entry.Id).ToListAsync(Ct));
        audit.Select(entry => entry.Action).ShouldBe(["prediction.created", "prediction.linked"]);
        var details = string.Join(' ', audit.Select(entry => JsonSerializer.Serialize(entry.Details)));
        details.ShouldContain("\"source\":\"backlog\"");
        details.ShouldNotContain("archive");
        using var journal = await Demo.GetJsonAsync("/audit?pageSize=100");
        journal.RootElement.GetRawText().ShouldNotContain("prediction.");
        journal.RootElement.GetRawText().ShouldNotContain("DEMO-719");

        Factory.Logs.EventsSince(mark).ShouldNotContainSecrets(
            ("tracker token", BacklogFixture.TrackerToken),
            ("title", "large archive"),
            ("description", "stream the file"));
    }

    [Fact]
    public async Task FromBacklog_ARefusal_IsSavedAndNotLinked()
    {
        using var json = await (await FromBacklogAsync("DEMO-716", confident: true)).ExpectAsync(HttpStatusCode.Created);

        var forecast = json.RootElement.GetProperty("forecast");
        forecast.GetProperty("status").GetString().ShouldBe("abstained");
        forecast.GetProperty("abstain").GetProperty("reason").GetString().ShouldBe("noHistory");
        forecast.GetProperty("linkedExternalKey").ValueKind.ShouldBe(JsonValueKind.Null);
        forecast.GetProperty("confidentInTask").GetBoolean().ShouldBeTrue();
        var stored = await StoredAsync(forecast.GetProperty("id").GetGuid());
        stored.Key.ShouldBeNull();
        stored.Source.ShouldBe(LinkSource.Manual);
    }

    [Fact]
    public async Task FromBacklog_Errors_ForADoneIssue_AnUnknownKey_AnotherProject_AndABadBody()
    {
        var done = Truth.Project("DEMO").Issues.First(issue => issue.IsDone).Key;
        var count = await ForecastCountAsync();

        await (await FromBacklogAsync(done)).AssertProblemAsync(HttpStatusCode.Conflict, "forecast.already_resolved");
        await (await FromBacklogAsync("DEMO-99999")).AssertProblemAsync(HttpStatusCode.NotFound, "issue.not_found_in_tracker");
        await (await FromBacklogAsync("SMALL-1")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalKey", "wrong_project");
        await (await FromBacklogAsync("nonsense")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalKey", "invalid_format");
        await (await Demo.SendAsync(HttpMethod.Post, "/forecasts/from-backlog", new { }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalKey", "required");

        (await ForecastCountAsync()).ShouldBe(count);
    }

    [Fact]
    public async Task FromBacklog_AfterTheIssueIsCompletedAndImported_TheForecastGetsItsActualTime_AndTheKeyIsResolved()
    {
        var open = Truth.Project("DEMO").Issues.Last(issue => !issue.IsDone && issue.IssueType == "Story").Key;
        using var made = await (await FromBacklogAsync(open)).ExpectAsync(HttpStatusCode.Created);
        var id = made.RootElement.GetProperty("forecast").GetProperty("id").GetGuid();
        made.RootElement.GetProperty("forecast").GetProperty("status").GetString().ShouldBe("ok");

        var at = DateTimeOffset.UtcNow;
        Factory.Source.WithTimeSpent("DEMO", open, 333, at);
        Factory.Source.Complete("DEMO", open, at);
        await Demo.StartSyncAcceptedAsync("incremental");

        using var read = await Demo.GetJsonAsync($"/forecasts/{id}");
        read.RootElement.GetProperty("actual").GetProperty("effortMinutes").GetInt32().ShouldBe(333);
        read.RootElement.GetProperty("linkedSource").GetString().ShouldBe("backlog");
        await (await FromBacklogAsync(open)).AssertProblemAsync(HttpStatusCode.Conflict, "forecast.already_resolved");
    }

    [Fact]
    public async Task FromBacklog_TheSameKeyAtTheSameTime_GivesOneForecast()
    {
        var key = "DEMO-720";
        var count = await ForecastCountAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FromBacklogAsync(key, _fixture.Developer.AccessToken)));

        responses.Select(response => response.StatusCode).Order().ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Created]);
        var ids = new List<Guid>();
        foreach (var response in responses)
        {
            using var json = JsonDocument.Parse(await response.BodyAsync());
            ids.Add(json.RootElement.GetProperty("forecast").GetProperty("id").GetGuid());
        }

        ids.Distinct().Count().ShouldBe(1);
        (await ForecastCountAsync()).ShouldBe(count + 1);
    }

    // ---- A batch ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Batch_PartialFailures_DoNotUndoTheRest_AndEveryForecastIsStored()
    {
        var done = Truth.Project("DEMO").Issues.First(issue => issue.IsDone).Key;
        var open = Truth.Project("DEMO").Issues.First(issue => !issue.IsDone).Key;
        var count = await ForecastCountAsync();

        var response = await Demo.SendAsync(
            HttpMethod.Post,
            "/forecasts/from-backlog/batch",
            new { externalKeys = new[] { open, "DEMO-99999", done, "DEMO-717", "bad", "DEMO-718", open } });

        using var json = await response.ExpectAsync(HttpStatusCode.OK);
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(7);
        string? Code(int index) => items[index].GetProperty("error") is { ValueKind: JsonValueKind.Object } error ? error.GetProperty("code").GetString() : null;
        Enumerable.Range(0, 7).Select(Code).ShouldBe(
            [null, "issue.not_found_in_tracker", "forecast.already_resolved", null, "validation.failed", null, null]);
        items[0].GetProperty("linked").GetBoolean().ShouldBeTrue();
        items[3].GetProperty("forecastStatus").GetString().ShouldBe("abstained", "a spike: a type the history does not have");
        items[3].GetProperty("linked").GetBoolean().ShouldBeFalse();
        items[4].GetProperty("error").GetProperty("errors").GetProperty("externalKey")[0].GetString().ShouldBe("invalid_format");
        items[6].GetProperty("reused").GetBoolean().ShouldBeTrue();
        items[6].GetProperty("forecastId").GetGuid().ShouldBe(items[0].GetProperty("forecastId").GetGuid());
        (await ForecastCountAsync()).ShouldBe(count + 3);

        foreach (var index in new[] { 0, 3, 5 })
        {
            using var stored = await Demo.GetJsonAsync($"/forecasts/{items[index].GetProperty("forecastId").GetGuid()}");
            stored.RootElement.GetProperty("revision").GetInt32().ShouldBe(1);
        }
    }

    [Fact]
    public async Task Batch_ANullKey_IsAnErrorOfThatItem()
    {
        var response = await Demo.SendAsync(HttpMethod.Post, "/forecasts/from-backlog/batch", new { externalKeys = new string?[] { null } });

        using var json = await response.ExpectAsync(HttpStatusCode.OK);
        var error = json.RootElement.GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("validation.failed");
        error.GetProperty("errors").GetProperty("externalKey")[0].GetString().ShouldBe("required");
        Factory.Adapter.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Batch_TheListOfKeys_IsLimitedToThirty()
    {
        await (await Demo.SendAsync(HttpMethod.Post, "/forecasts/from-backlog/batch", new { externalKeys = Enumerable.Range(1, 31).Select(i => $"DEMO-{i}") }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalKeys", "too_many");
        await (await Demo.SendAsync(HttpMethod.Post, "/forecasts/from-backlog/batch", new { externalKeys = Array.Empty<string>() }))
            .AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "externalKeys", "required");
        Factory.Adapter.Calls.ShouldBe(0);
    }
}
