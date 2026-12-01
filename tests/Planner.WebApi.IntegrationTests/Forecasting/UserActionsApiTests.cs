using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// What the user did to a forecast (exclusions with their reason and note, issues added by hand, "my estimate") is state of the forecast
/// (plan 17a, ADR 0019). The first three tests are the regressions of the three symptoms of the defect, written before the fix.
/// </summary>
[Collection(ForecastTestGroup.Name)]
[Trait("UC", "UC-03")]
public class UserActionsApiTests
{
    private const string Note = "this one was a migration, not an export";

    private readonly ForecastFixture _fixture;

    public UserActionsApiTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object ExportRequest() => new
    {
        title = "Export download csv archive dump",
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        userEstimateMinutes = 300,
    };

    private static string ForecastsUrl(SyncWorld world, string suffix = "") => $"/api/v1/projects/{world.ProjectId}/forecasts{suffix}";

    private async Task<JsonElement> SendOkAsync(SyncWorld world, HttpMethod method, string suffix, object? body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await SyncWorld.SendAsync(_fixture.Demo.Client, method, ForecastsUrl(world, suffix), world.Token, body);
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        using var json = await response.ReadJsonAsync();
        return json.RootElement.Clone();
    }

    private Task<JsonElement> CreateAsync(SyncWorld world)
        => SendOkAsync(world, HttpMethod.Post, string.Empty, ExportRequest(), HttpStatusCode.Created);

    private Task<JsonElement> RecalculateAsync(SyncWorld world, Guid id, object body)
        => SendOkAsync(world, HttpMethod.Post, $"/{id}/recalculate", body);

    private Task<JsonElement> GetAsync(SyncWorld world, Guid id) => SendOkAsync(world, HttpMethod.Get, $"/{id}", null);

    private static Guid IdOf(JsonElement forecast) => forecast.GetProperty("id").GetGuid();

    private static Guid[] ShownIds(JsonElement forecast)
        => [.. forecast.GetProperty("analogs").EnumerateArray().Select(a => a.GetProperty("issueId").GetGuid())];

    private static JsonElement Analog(JsonElement forecast, Guid issueId)
        => forecast.GetProperty("analogs").EnumerateArray().Single(a => a.GetProperty("issueId").GetGuid() == issueId);

    private Task<Guid> StoryOutsideAsync(SyncWorld world, Guid[] shown)
        => _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == world.ProjectId && i.IsEligible && i.Features!.IssueType == "story" && !shown.Contains(i.Id))
            .OrderBy(i => i.ExternalKey)
            .Select(i => i.Id)
            .FirstAsync(Ct));

    private async Task<Guid> StoryOfAnotherThemeAsync(SyncWorld world)
    {
        var keys = Truth.Eligible("DEMO").Where(truth => truth.Theme != "export").Select(truth => truth.Key).ToList();
        return await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == world.ProjectId && i.IsEligible && i.Features!.IssueType == "story" && keys.Contains(i.ExternalKey))
            .OrderBy(i => i.ExternalKey)
            .Select(i => i.Id)
            .FirstAsync(Ct));
    }

    /// <summary>A project of its own whose minimum number of analogs is the size of the cluster less <paramref name="margin"/>.</summary>
    private async Task<(SyncWorld World, int ClusterCount)> ProjectNearARefusalAsync(int margin)
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "DEMO");
        await world.StartSyncAcceptedAsync("full");

        var probe = await CreateAsync(world);
        var count = probe.GetProperty("analogCount").GetInt32();
        count.ShouldBeGreaterThanOrEqualTo(8);
        await _fixture.ChangeProjectAsync(world.ProjectId, project =>
            project.ChangeForecastParameters(ForecastParameters.Default with { NMin = count - margin }, DateTimeOffset.UtcNow).ShouldBeTrue());

        return (world, count);
    }

    // ---- symptom 1: a recalculation that does not send a part of the state resets it ------------------------------------

    [DockerFact]
    public async Task Symptom1_ARecalculationWithoutTheFields_KeepsTheExclusionsTheAddedIssuesAndMyEstimate()
    {
        var world = _fixture.Demo;
        var created = await CreateAsync(world);
        var excludedId = ShownIds(created)[0];
        var forcedId = await StoryOutsideAsync(world, ShownIds(created));
        await RecalculateAsync(
            world,
            IdOf(created),
            new
            {
                excluded = new[] { new { issueId = excludedId, reason = "anomaly", note = Note } },
                forced = new[] { forcedId },
                userEstimateMinutes = 240,
            });

        var again = await RecalculateAsync(world, IdOf(created), new { });

        again.GetProperty("input").GetProperty("userEstimateMinutes").ValueKind.ShouldBe(JsonValueKind.Number, "my estimate stays");
        again.GetProperty("input").GetProperty("userEstimateMinutes").GetInt32().ShouldBe(240);
        var excluded = Analog(again, excludedId);
        excluded.GetProperty("excluded").GetBoolean().ShouldBeTrue("the exclusion stays");
        excluded.GetProperty("exclusionReason").GetString().ShouldBe("anomaly");
        excluded.GetProperty("exclusionNote").GetString().ShouldBe(Note);
        Analog(again, forcedId).GetProperty("addedManually").GetBoolean().ShouldBeTrue("the added issue stays");
    }

    // ---- symptom 2: a refusal forgets the actions ------------------------------------------------------------------------

    [DockerFact]
    public async Task Symptom2_ARefusalKeepsTheActions_AndTheNextRecalculationStartsFromThem()
    {
        var (world, count) = await ProjectNearARefusalAsync(margin: 1);
        var created = await CreateAsync(world);
        created.GetProperty("status").GetString().ShouldBe("ok");
        var excludedIds = ShownIds(created)[..2];

        var refused = await RecalculateAsync(
            world,
            IdOf(created),
            new { excluded = excludedIds.Select(issueId => new { issueId, reason = "tooOld", note = Note }).ToArray() });
        refused.GetProperty("status").GetString().ShouldBe("abstained");

        // Nothing sent: the refusal stands, because the exclusions are still there.
        var stillRefused = await RecalculateAsync(world, IdOf(created), new { });
        stillRefused.GetProperty("status").GetString().ShouldBe("abstained", "the exclusions of a refusal are not forgotten");
        stillRefused.GetProperty("abstain").GetProperty("analogCount").GetInt32().ShouldBe(count - 2);

        // Only an issue of another theme (so of another cluster) is added: the forecast is possible again, with the same exclusions.
        var outsider = await StoryOfAnotherThemeAsync(world);
        var ok = await RecalculateAsync(world, IdOf(created), new { forced = new[] { outsider } });
        ok.GetProperty("status").GetString().ShouldBe("ok");
        ok.GetProperty("analogCount").GetInt32().ShouldBe(count - 1);
        foreach (var issueId in excludedIds)
        {
            Analog(ok, issueId).GetProperty("excluded").GetBoolean().ShouldBeTrue();
            Analog(ok, issueId).GetProperty("exclusionReason").GetString().ShouldBe("tooOld");
            Analog(ok, issueId).GetProperty("exclusionNote").GetString().ShouldBe(Note);
        }
    }

    // ---- symptom 3: the answer does not give the actions in full -----------------------------------------------------------

    [DockerFact]
    public async Task Symptom3_TheAnswerGivesTheActionsInFull_AlsoForARefusal_AndANullNoteKeepsTheStoredOne()
    {
        var (world, _) = await ProjectNearARefusalAsync(margin: 1);
        var created = await CreateAsync(world);
        var excludedIds = ShownIds(created)[..2];
        var forcedId = ShownIds(created)[2];

        var refused = await RecalculateAsync(
            world,
            IdOf(created),
            new
            {
                excluded = excludedIds.Select(issueId => new { issueId, reason = "tooOld", note = Note }).ToArray(),
                forced = new[] { forcedId },
            });
        refused.GetProperty("status").GetString().ShouldBe("abstained");

        // After a reload of the page the client has only what GET answers.
        var read = await GetAsync(world, IdOf(created));
        AssertActions(read, excludedIds, forcedId);

        // The client of the author sends the state back with "note": null; the notes stay.
        var again = await RecalculateAsync(
            world,
            IdOf(created),
            new
            {
                excluded = excludedIds.Select(issueId => new { issueId, reason = "tooOld", note = (string?)null }).ToArray(),
                forced = new[] { forcedId },
            });
        AssertActions(again, excludedIds, forcedId);
    }

    [DockerFact]
    public async Task Symptom3_TheStateSentBackWithANullNote_DoesNotEraseTheNote()
    {
        var world = _fixture.Demo;
        var created = await CreateAsync(world);
        var excludedId = ShownIds(created)[0];
        await RecalculateAsync(world, IdOf(created), new { excluded = new[] { new { issueId = excludedId, reason = "anomaly", note = Note } } });

        var again = await RecalculateAsync(
            world,
            IdOf(created),
            new { excluded = new[] { new { issueId = excludedId, reason = "anomaly", note = (string?)null } } });

        Analog(again, excludedId).GetProperty("exclusionNote").GetString().ShouldBe(Note);
    }

    // ---- left out, null, value: as the bytes of a request say it ----------------------------------------------------------

    private async Task<JsonElement> RecalculateRawAsync(SyncWorld world, Guid id, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ForecastsUrl(world, $"/{id}/recalculate"))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", world.Token);
        var response = await _fixture.Demo.Client.SendAsync(request, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await response.ReadJsonAsync();
        return json.RootElement.Clone();
    }

    private static void ShouldHold(JsonElement forecast, int excluded, int forced, int? estimate)
    {
        var actions = forecast.GetProperty("userActions");
        actions.GetProperty("excluded").GetArrayLength().ShouldBe(excluded);
        actions.GetProperty("forced").GetArrayLength().ShouldBe(forced);
        var stored = forecast.GetProperty("input").GetProperty("userEstimateMinutes");
        (stored.ValueKind == JsonValueKind.Null ? (int?)null : stored.GetInt32()).ShouldBe(estimate);
    }

    [DockerFact]
    public async Task AMember_LeftOut_KeepsTheStoredValue_AndSentAsNullOrEmpty_ClearsIt()
    {
        var world = _fixture.Demo;
        var created = await CreateAsync(world);
        ShouldHold(created, 0, 0, 300);
        var id = IdOf(created);
        var excludedId = ShownIds(created)[0];
        var forcedId = await StoryOutsideAsync(world, ShownIds(created));
        var full = $$"""
            { "excluded": [ { "issueId": "{{excludedId}}", "reason": "otherTechnology", "note": "{{Note}}" } ], "forced": [ "{{forcedId}}" ], "userEstimateMinutes": 240 }
            """;

        ShouldHold(await RecalculateRawAsync(world, id, full), 1, 1, 240);
        ShouldHold(await RecalculateRawAsync(world, id, "{}"), 1, 1, 240);

        ShouldHold(await RecalculateRawAsync(world, id, """{ "userEstimateMinutes": null }"""), 1, 1, null);
        ShouldHold(await RecalculateRawAsync(world, id, "{}"), 1, 1, null);
        ShouldHold(await RecalculateRawAsync(world, id, """{ "userEstimateMinutes": 90 }"""), 1, 1, 90);

        ShouldHold(await RecalculateRawAsync(world, id, """{ "excluded": [] }"""), 0, 1, 90);
        ShouldHold(await RecalculateRawAsync(world, id, """{ "forced": null }"""), 0, 0, 90);

        ShouldHold(await RecalculateRawAsync(world, id, full), 1, 1, 240);
        ShouldHold(await RecalculateRawAsync(world, id, """{ "excluded": null }"""), 0, 1, 240);
        ShouldHold(await RecalculateRawAsync(world, id, """{ "forced": [] }"""), 0, 0, 240);

        // The names of the members are not case-sensitive, and one the contract does not have changes nothing.
        ShouldHold(await RecalculateRawAsync(world, id, """{ "UserEstimateMinutes": 75, "weightHints": [] }"""), 0, 0, 75);

        // The note: kept when it is not sent, removed by an empty text.
        await RecalculateRawAsync(world, id, full);
        var kept = await RecalculateRawAsync(world, id, $$"""{ "excluded": [ { "issueId": "{{excludedId}}" } ] }""");
        kept.GetProperty("userActions").GetProperty("excluded")[0].GetProperty("note").GetString().ShouldBe(Note);
        kept.GetProperty("userActions").GetProperty("excluded")[0].GetProperty("reason").ValueKind.ShouldBe(JsonValueKind.Null);
        var removed = await RecalculateRawAsync(world, id, $$"""{ "excluded": [ { "issueId": "{{excludedId}}", "note": "" } ] }""");
        removed.GetProperty("userActions").GetProperty("excluded")[0].GetProperty("note").ValueKind.ShouldBe(JsonValueKind.Null);

        // Reading it back gives the same actions as the answer of the recalculation.
        var read = await GetAsync(world, id);
        read.GetProperty("userActions").GetRawText().ShouldBe(removed.GetProperty("userActions").GetRawText());

        // And all of it cancelled explicitly.
        ShouldHold(await RecalculateRawAsync(world, id, """{ "excluded": [], "forced": [], "userEstimateMinutes": null }"""), 0, 0, null);
    }

    [DockerFact]
    public async Task AStoredAddedIssueThatCanNoLongerCount_IsDroppedWithoutAnError_AndTheAuditSaysWhich()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "DEMO");
        await world.StartSyncAcceptedAsync("full");
        var created = await CreateAsync(world);
        var id = IdOf(created);
        var forcedId = await StoryOutsideAsync(world, ShownIds(created));
        await RecalculateAsync(world, id, new { forced = new[] { forcedId } });

        // The issue stops being usable, as an import would write it, and the history is read again.
        await _fixture.QueryAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE planner.issue SET is_eligible = false, ineligible_reason = 'excluded_resolution' WHERE id = {forcedId}", Ct));
        await _fixture.QueryAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE planner.project SET index_version = index_version + 1 WHERE id = {world.ProjectId}", Ct));

        // Sent: an error, as before. Left out: dropped.
        var sent = await SyncWorld.SendAsync(
            _fixture.Demo.Client, HttpMethod.Post, ForecastsUrl(world, $"/{id}/recalculate"), world.Token, new { forced = new[] { forcedId } });
        sent.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using (var problem = await sent.ReadJsonAsync())
        {
            problem.RootElement.GetProperty("errors").GetProperty("forced")[0].GetString().ShouldBe("not_found");
        }

        var recalculated = await RecalculateAsync(world, id, new { });

        recalculated.GetProperty("userActions").GetProperty("forced").GetArrayLength().ShouldBe(0);
        recalculated.GetProperty("revision").GetInt32().ShouldBe(3);
        var details = await _fixture.QueryAsync(db => db.AuditLog.AsNoTracking()
            .Where(entry => entry.TargetId == id.ToString() && entry.Action == AuditActions.PredictionRecalculated)
            .OrderByDescending(entry => entry.Id)
            .Select(entry => entry.Details)
            .FirstAsync(Ct));
        JsonSerializer.Serialize(details).ShouldContain($"\"skippedForcedIssueIds\":[\"{forcedId}\"]");
    }

    private static void AssertActions(JsonElement forecast, Guid[] excludedIds, Guid forcedId)
    {
        forecast.TryGetProperty("userActions", out var actions).ShouldBeTrue("the answer gives the actions of the user");
        var excluded = actions.GetProperty("excluded").EnumerateArray().ToArray();
        excluded.Select(e => e.GetProperty("issueId").GetGuid()).ShouldBe(excludedIds, ignoreOrder: true);
        excluded.ShouldAllBe(e => e.GetProperty("reason").GetString() == "tooOld" && e.GetProperty("note").GetString() == Note);
        actions.GetProperty("forced").EnumerateArray().Select(e => e.GetGuid()).ShouldBe([forcedId]);
    }
}
