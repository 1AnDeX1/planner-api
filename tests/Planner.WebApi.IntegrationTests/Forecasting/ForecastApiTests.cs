using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// Forecasts end to end on the imported demo projects: HTTP, the use cases, a real PostgreSQL, the demo tracker. Every number about the
/// history is checked against <see cref="Truth"/> (what the generator built the data to be), not against a constant.
/// </summary>
[Collection(ForecastTestGroup.Name)]
[Trait("UC", "UC-02")]
public class ForecastApiTests
{
    private const string PrivateTitle = "Export download csv archive for the Zebra-Private-Project";
    private const string PrivateDescription = "Confidential description with the word quokkaquokka in it";
    private const string PrivateNote = "a very private note about the anomaly 7731";

    private readonly ForecastFixture _fixture;

    public ForecastApiTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A new issue in the theme "export": the component, labels and words are those of Themes.cs.
    private static object ExportRequest(string title = "Export download csv archive dump", string? description = null, int? estimate = 300) => new
    {
        title,
        description,
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        userEstimateMinutes = estimate,
    };

    private static string ForecastsUrl(SyncWorld world, string suffix = "") => $"/api/v1/projects/{world.ProjectId}/forecasts{suffix}";

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? token, object? body = null)
        => SyncWorld.SendAsync(_fixture.Demo.Client, method, url, token, body);

    private async Task<JsonDocument> CreateAsync(SyncWorld world, string token, object? body = null)
    {
        var response = await SendAsync(HttpMethod.Post, ForecastsUrl(world), token, body ?? ExportRequest());
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.ReadJsonAsync();
    }

    private async Task<JsonDocument> RecalculateAsync(SyncWorld world, string token, Guid id, object body)
    {
        var response = await SendAsync(HttpMethod.Post, ForecastsUrl(world, $"/{id}/recalculate"), token, body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.ReadJsonAsync();
    }

    private async Task<string> GetRawAsync(SyncWorld world, string token, Guid id)
    {
        var response = await SendAsync(HttpMethod.Get, ForecastsUrl(world, $"/{id}"), token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static string Code(JsonDocument problem) => problem.RootElement.GetProperty("code").GetString()!;

    // ---- 19. the whole path on DEMO ---------------------------------------------------------------------------------------

    [DockerFact]
    public async Task CreateForecast_OnDemoInTheExportTheme_GivesAnOkForecastMadeOfExportAnalogs()
    {
        var truth = Truth.Of("DEMO");

        var response = await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo), _fixture.Demo.Token, ExportRequest());

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var json = await response.ReadJsonAsync();
        var root = json.RootElement;
        response.Headers.Location!.AbsolutePath.ShouldEndWith($"/forecasts/{root.GetProperty("id").GetGuid()}");

        root.GetProperty("status").GetString().ShouldBe("ok");
        root.GetProperty("revision").GetInt32().ShouldBe(1);
        var p15 = root.GetProperty("p15Minutes").GetInt32();
        var p50 = root.GetProperty("p50Minutes").GetInt32();
        var p85 = root.GetProperty("p85Minutes").GetInt32();
        p15.ShouldBeLessThanOrEqualTo(p50);
        p50.ShouldBeLessThanOrEqualTo(p85);
        root.GetProperty("source").GetString().ShouldBe("cluster");
        foreach (var gone in new[] { "z", "breakdown", "calibration", "effectiveAnalogCount" })
        {
            root.TryGetProperty(gone, out _).ShouldBeFalse($"{gone} is gone with the earlier engine");
        }

        root.GetProperty("model").GetProperty("engine").GetString().ShouldBe("cluster");
        root.GetProperty("model").GetProperty("version").GetString().ShouldBe("cluster-1.0");
        root.GetProperty("textMode").GetProperty("requested").GetString().ShouldBe("words");
        root.GetProperty("textMode").GetProperty("used").GetString().ShouldBe("words");
        root.GetProperty("textMode").GetProperty("fallbackReason").ValueKind.ShouldBe(JsonValueKind.Null);
        var cluster = root.GetProperty("cluster");
        cluster.GetProperty("size").GetInt32().ShouldBeGreaterThanOrEqualTo(5);
        cluster.GetProperty("similarity").GetDouble().ShouldBeInRange(0.2, 1.0);
        cluster.GetProperty("merged").ValueKind.ShouldBeOneOf(JsonValueKind.True, JsonValueKind.False);
        root.GetProperty("analogCount").GetInt32().ShouldBe(cluster.GetProperty("size").GetInt32(), "nothing was excluded");
        root.GetProperty("nominalCoverage").GetDouble().ShouldBe(0.7);
        root.GetProperty("abstain").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("previous").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("risk").GetProperty("level").GetString().ShouldBeOneOf("low", "medium", "high");
        root.GetProperty("input").GetProperty("issueType").GetString().ShouldBe("story");

        var asOf = root.GetProperty("asOf").GetDateTimeOffset();
        var analogs = root.GetProperty("analogs").EnumerateArray().ToArray();
        analogs.Length.ShouldBe(Math.Min(10, cluster.GetProperty("size").GetInt32()));
        analogs.Select(a => a.GetProperty("similarity").GetDouble()).ShouldBe(analogs.Select(a => a.GetProperty("similarity").GetDouble()).OrderDescending());

        var themed = 0;
        foreach (var analog in analogs)
        {
            var key = analog.GetProperty("key").GetString()!;
            var fact = truth.ByKey(key);
            analog.GetProperty("targetMinutes").GetInt32().ShouldBe(fact.TargetMinutes!.Value, key);
            analog.GetProperty("targetSource").GetString().ShouldBe(fact.TargetSource == Planner.Domain.Issues.TargetSource.Worklog ? "worklog" : "estimate", key);
            analog.GetProperty("completedAt").GetDateTimeOffset().ShouldBeLessThan(asOf, key);
            analog.GetProperty("url").GetString().ShouldNotBeNullOrEmpty();
            analog.TryGetProperty("weight", out _).ShouldBeFalse("there are no weights: the analogs of a cluster count alike");
            analog.TryGetProperty("distance", out _).ShouldBeFalse();
            var why = analog.GetProperty("whySimilar");
            foreach (var block in new[] { "text", "labels", "area" })
            {
                why.GetProperty(block).GetDouble().ShouldBeInRange(0.0, 1.0, $"{key} {block}");
            }

            if (fact.Theme == "export")
            {
                themed++;
                why.GetProperty("area").GetDouble().ShouldBe(1.0, 1e-9, $"{key} is of the theme and shares the component");
            }
        }

        themed.ShouldBeGreaterThanOrEqualTo((analogs.Length * 7) / 10, "most of the analogs come from the theme of the request");

        // The answer says how many of the analogs rest on a logged time and how many on an estimate (no weighting by source: only the counts).
        var sources = root.GetProperty("analogSources");
        sources.GetProperty("worklog").GetInt32().ShouldBe(analogs.Count(a => a.GetProperty("targetSource").GetString() == "worklog"));
        sources.GetProperty("estimate").GetInt32().ShouldBe(analogs.Count(a => a.GetProperty("targetSource").GetString() == "estimate"));
        (sources.GetProperty("worklog").GetInt32() + sources.GetProperty("estimate").GetInt32()).ShouldBe(analogs.Length);
    }

    // ---- 20. refusals -----------------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task CreateForecast_OnSmall_RefusesWithTooFewIssues()
    {
        // A project of its own with the minimum at the largest value the validation allows, straight through the aggregate: 12 usable issues are never enough.
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        await world.StartSyncAcceptedAsync("full");
        await _fixture.ChangeProjectAsync(world.ProjectId, project =>
            project.ChangeForecastParameters(ForecastParameters.Default with { NMin = 500 }, DateTimeOffset.UtcNow).ShouldBeTrue());
        var theme = await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == world.ProjectId && i.IsEligible)
            .Select(i => new { i.Features!.IssueType, i.Features.Summary }).FirstAsync(Ct));

        var response = await SendAsync(HttpMethod.Post, ForecastsUrl(world), world.Token, new { title = theme.Summary, issueType = theme.IssueType });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var json = await response.ReadJsonAsync();
        var root = json.RootElement;

        root.GetProperty("status").GetString().ShouldBe("abstained");
        root.GetProperty("p50Minutes").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("source").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("confidence").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("risk").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("cluster").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("analogs").GetArrayLength().ShouldBe(0);

        var abstain = root.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("tooFewIssues");
        abstain.GetProperty("analogCount").GetInt32().ShouldBeInRange(1, Truth.Eligible("SMALL").Count);
        abstain.GetProperty("requiredIssueCount").GetInt32().ShouldBe(500);
        var nearest = abstain.GetProperty("nearest").EnumerateArray().ToArray();
        nearest.Length.ShouldBeInRange(1, 5);
        nearest.Select(n => n.GetProperty("similarity").GetDouble()).ShouldBe(nearest.Select(n => n.GetProperty("similarity").GetDouble()).OrderDescending());
        nearest.Select(n => n.GetProperty("rank").GetInt32()).ShouldBe(Enumerable.Range(1, nearest.Length));
    }

    [DockerFact]
    public async Task CreateForecast_ForATypeNoIssueHas_RefusesWithNoHistory_EvenOnDemo()
    {
        using var json = await CreateAsync(_fixture.Demo, _fixture.Demo.Token, new { title = "Export download csv archive dump", issueType = "no-such-type" });

        var abstain = json.RootElement.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("noHistory");
        abstain.GetProperty("analogCount").GetInt32().ShouldBe(0);
        abstain.GetProperty("nearest").GetArrayLength().ShouldBe(0);
    }

    [DockerFact]
    public async Task CreateForecast_ForANewIssueWithNothingInCommonWithTheType_RefusesWithNoSimilar()
    {
        // No word, label or component the history has seen: the vector of the new issue is empty.
        List<string> labels = ["never-seen-label"];
        List<string> components = ["never-seen-component"];
        using var json = await CreateAsync(_fixture.Demo, _fixture.Demo.Token, new { title = "zzqq xxvv", issueType = "story", labels, components });

        json.RootElement.GetProperty("status").GetString().ShouldBe("abstained");
        json.RootElement.GetProperty("abstain").GetProperty("reason").GetString().ShouldBe("noSimilar");
        json.RootElement.GetProperty("abstain").GetProperty("nearest").GetArrayLength().ShouldBe(0);
    }

    [DockerFact]
    public async Task CreateForecast_OnAProjectWithoutHistory_RefusesWithNoHistory()
    {
        using var json = await CreateAsync(_fixture.NoHistory, _fixture.NoHistory.Token);

        json.RootElement.GetProperty("status").GetString().ShouldBe("abstained");
        var abstain = json.RootElement.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("noHistory");
        abstain.GetProperty("analogCount").GetInt32().ShouldBe(0);
        abstain.GetProperty("nearest").GetArrayLength().ShouldBe(0);
    }

    [Trait("UC", "UC-03")]
    [DockerFact]
    public async Task Recalculate_ExcludingEnoughIssues_EndsInATooFewIssuesRefusal()
    {
        // A project of its own. The first forecast shows how many analogs the cluster has; the minimum is then set to exactly that number,
        // straight through the aggregate, so that excluding two of them is enough to end in a refusal.
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "DEMO");
        await world.StartSyncAcceptedAsync("full");

        using var probe = await CreateAsync(world, world.Token);
        var count = probe.RootElement.GetProperty("analogCount").GetInt32();
        count.ShouldBeGreaterThanOrEqualTo(5);
        await _fixture.ChangeProjectAsync(world.ProjectId, project =>
            project.ChangeForecastParameters(ForecastParameters.Default with { NMin = count }, DateTimeOffset.UtcNow).ShouldBeTrue());

        using var created = await CreateAsync(world, world.Token);
        created.RootElement.GetProperty("status").GetString().ShouldBe("ok");
        created.RootElement.GetProperty("analogCount").GetInt32().ShouldBe(count);
        var id = created.RootElement.GetProperty("id").GetGuid();
        var excluded = created.RootElement.GetProperty("analogs").EnumerateArray().Take(2).Select(a => a.GetProperty("issueId").GetGuid()).ToArray();

        using var refused = await RecalculateAsync(
            world,
            world.Token,
            id,
            new { excluded = excluded.Select(issueId => new { issueId, reason = "other", note = (string?)null }).ToArray() });

        refused.RootElement.GetProperty("status").GetString().ShouldBe("abstained");
        refused.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
        var abstain = refused.RootElement.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("tooFewIssues");
        abstain.GetProperty("analogCount").GetInt32().ShouldBe(count - 2);
        abstain.GetProperty("requiredIssueCount").GetInt32().ShouldBe(count);
        abstain.GetProperty("nearest").GetArrayLength().ShouldBe(5);
        refused.RootElement.GetProperty("previous").GetProperty("p50Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p50Minutes").GetInt32());

        // GET gives the same answer.
        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(world, world.Token, id)), JsonNode.Parse(refused.RootElement.GetRawText())).ShouldBeTrue();
    }

    // ---- 21. recalculation ---------------------------------------------------------------------------------------------------

    [Trait("UC", "UC-03")]
    [DockerFact]
    public async Task Recalculate_ExclusionAndForcedIssue_ChangeTheNumbers_AndGetReturnsTheSameJson()
    {
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();
        var analogs = created.RootElement.GetProperty("analogs").EnumerateArray().ToArray();
        var first = analogs[0].GetProperty("issueId").GetGuid();
        var shown = analogs.Select(a => a.GetProperty("issueId").GetGuid()).ToHashSet();

        // An issue of the same type that the user adds by hand (one of another type could not be an analog).
        var outsider = (await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == _fixture.Demo.ProjectId && i.IsEligible && i.Features!.IssueType == "story").Select(i => i.Id).ToListAsync(Ct))).First(issue => !shown.Contains(issue));

        using var revised = await RecalculateAsync(
            _fixture.Demo,
            _fixture.Demo.Token,
            id,
            new
            {
                excluded = new[] { new { issueId = first, reason = "anomaly", note = "one-off" } },
                forced = new[] { outsider },
                userEstimateMinutes = 240,
            });

        var root = revised.RootElement;
        root.GetProperty("revision").GetInt32().ShouldBe(2);
        root.GetProperty("input").GetProperty("userEstimateMinutes").GetInt32().ShouldBe(240);
        var previous = root.GetProperty("previous");
        previous.GetProperty("revision").GetInt32().ShouldBe(1);
        previous.GetProperty("p15Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p15Minutes").GetInt32());
        previous.GetProperty("p50Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p50Minutes").GetInt32());
        previous.GetProperty("p85Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p85Minutes").GetInt32());
        previous.GetProperty("riskLevel").GetString().ShouldBe(created.RootElement.GetProperty("risk").GetProperty("level").GetString());

        // One analog out and one in: the count is the cluster minus the excluded plus the added.
        root.GetProperty("analogCount").GetInt32().ShouldBe(created.RootElement.GetProperty("analogCount").GetInt32());
        var revisedAnalogs = root.GetProperty("analogs").EnumerateArray().ToArray();
        var excluded = revisedAnalogs.Single(a => a.GetProperty("issueId").GetGuid() == first);
        excluded.GetProperty("excluded").GetBoolean().ShouldBeTrue();
        excluded.GetProperty("exclusionReason").GetString().ShouldBe("anomaly");
        excluded.GetProperty("exclusionNote").GetString().ShouldBe("one-off");

        // The one the user added is shown and flagged.
        revisedAnalogs.Length.ShouldBeGreaterThanOrEqualTo(analogs.Length + 1);
        revisedAnalogs.Single(a => a.GetProperty("issueId").GetGuid() == outsider).GetProperty("addedManually").GetBoolean().ShouldBeTrue();

        // Reading it back is the same JSON as the answer of the recalculation.
        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(_fixture.Demo, _fixture.Demo.Token, id)), JsonNode.Parse(root.GetRawText())).ShouldBeTrue();

        // Both lists sent empty (a list that is left out keeps the stored one, plan 17a): every action is cancelled and the numbers of the first
        // revision are back.
        using var cancelled = await RecalculateAsync(
            _fixture.Demo,
            _fixture.Demo.Token,
            id,
            new { excluded = Array.Empty<object>(), forced = Array.Empty<Guid>(), userEstimateMinutes = 300 });
        var back = cancelled.RootElement;
        back.GetProperty("revision").GetInt32().ShouldBe(3);
        foreach (var name in new[] { "p15Minutes", "p50Minutes", "p85Minutes", "analogCount" })
        {
            back.GetProperty(name).GetInt32().ShouldBe(created.RootElement.GetProperty(name).GetInt32(), name);
        }

        back.GetProperty("analogs").EnumerateArray().Select(a => a.GetProperty("issueId").GetGuid())
            .ShouldBe(analogs.Select(a => a.GetProperty("issueId").GetGuid()));
        back.GetProperty("analogs").EnumerateArray().ShouldAllBe(a => !a.GetProperty("excluded").GetBoolean() && !a.GetProperty("addedManually").GetBoolean());
        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(_fixture.Demo, _fixture.Demo.Token, id)), JsonNode.Parse(back.GetRawText())).ShouldBeTrue();
    }

    [DockerFact]
    public async Task Create_GetAndList_AgreeOnTheSameForecast()
    {
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token, ExportRequest("Export the quarterly archive"));
        var id = created.RootElement.GetProperty("id").GetGuid();

        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(_fixture.Demo, _fixture.Demo.Token, id)), JsonNode.Parse(created.RootElement.GetRawText())).ShouldBeTrue();

        var list = await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo) + "?page=1&pageSize=100", _fixture.Demo.Token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var listJson = await list.ReadJsonAsync();
        var item = listJson.RootElement.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        item.GetProperty("title").GetString().ShouldBe("Export the quarterly archive");
        item.GetProperty("p50Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p50Minutes").GetInt32());
        item.GetProperty("status").GetString().ShouldBe("ok");
        item.GetProperty("revision").GetInt32().ShouldBe(1);
    }

    // ---- 22. authorization and privacy of access --------------------------------------------------------------------------

    [DockerFact]
    public async Task Forecasts_WithoutAToken_AreUnauthorized()
    {
        (await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo), null, ExportRequest())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo), null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo, $"/{Guid.NewGuid()}"), null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q=ab", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task Forecasts_OfAProjectOfSomebodyElse_AreProjectNotFound()
    {
        var token = _fixture.Stranger.AccessToken;
        var calls = new[]
        {
            await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo), token, ExportRequest()),
            await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo), token),
            await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo, $"/{Guid.NewGuid()}"), token),
            await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo, $"/{Guid.NewGuid()}/recalculate"), token, new { }),
            await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q=ab", token),
            await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/{Guid.NewGuid()}", token),
        };

        foreach (var call in calls)
        {
            call.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            using var json = await call.ReadJsonAsync();
            Code(json).ShouldBe("project.not_found");
        }
    }

    [DockerFact]
    public async Task AForecast_IsReadableAndChangeableByItsAuthorOnly_TeamLeadIncluded()
    {
        // A developer may forecast; the team lead cannot see it, and the developer cannot see the team lead's.
        using var byDeveloper = await CreateAsync(_fixture.Demo, _fixture.Developer.AccessToken);
        using var byLead = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
        var developerForecast = byDeveloper.RootElement.GetProperty("id").GetGuid();
        var leadForecast = byLead.RootElement.GetProperty("id").GetGuid();

        foreach (var (token, foreign) in new[] { (_fixture.Demo.Token, developerForecast), (_fixture.Developer.AccessToken, leadForecast) })
        {
            var read = await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo, $"/{foreign}"), token);
            read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            using (var json = await read.ReadJsonAsync())
            {
                Code(json).ShouldBe("forecast.not_found");
            }

            var recalculate = await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo, $"/{foreign}/recalculate"), token, new { });
            recalculate.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            using var recalculated = await recalculate.ReadJsonAsync();
            Code(recalculated).ShouldBe("forecast.not_found");
        }

        // Each list holds the author's own forecasts only.
        foreach (var (token, own, foreign) in new[] { (_fixture.Demo.Token, leadForecast, developerForecast), (_fixture.Developer.AccessToken, developerForecast, leadForecast) })
        {
            var list = await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo) + "?pageSize=100", token);
            using var json = await list.ReadJsonAsync();
            var ids = json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToArray();
            ids.ShouldContain(own);
            ids.ShouldNotContain(foreign);
        }

        // And the foreign forecast was not touched.
        JsonNode.Parse(await GetRawAsync(_fixture.Demo, _fixture.Developer.AccessToken, developerForecast))!["revision"]!.GetValue<int>().ShouldBe(1);
    }

    // ---- 23. no leak of the future ----------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task CreateForecast_AtADateInThePast_UsesOnlyIssuesCompletedBeforeIt()
    {
        var completions = Truth.Eligible("DEMO")
            .Select(truth => ActiveTimeOracle.CompletedAt(Truth.Issue("DEMO", truth.Key))!.Value)
            .Order()
            .ToArray();
        var asOf = completions[299].AddMinutes(1);
        var before = completions.Count(completedAt => completedAt < asOf);
        before.ShouldBeGreaterThanOrEqualTo(300);
        before.ShouldBeLessThan(completions.Length);

        _fixture.Factory.Time.Set(asOf);
        try
        {
            using var json = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
            var root = json.RootElement;

            root.GetProperty("asOf").GetDateTimeOffset().ShouldBe(asOf);
            root.GetProperty("analogs").EnumerateArray()
                .ShouldAllBe(a => a.GetProperty("completedAt").GetDateTimeOffset() < asOf);
            var id = root.GetProperty("id").GetGuid();
            var analogCount = await _fixture.QueryAsync(db => db.Predictions.AsNoTracking().Where(p => p.Id == id).Select(p => p.AnalogCount).SingleAsync(Ct));
            analogCount.ShouldBeLessThanOrEqualTo(before, "the analogs are a part of what was completed before the moment of the forecast");

            // A recalculation made today keeps the moment of the forecast: nothing newer gets in, and an issue completed later cannot be added.
            _fixture.Factory.Time.Set(null);
            using var again = await RecalculateAsync(_fixture.Demo, _fixture.Demo.Token, id, new { });
            again.RootElement.GetProperty("asOf").GetDateTimeOffset().ShouldBe(asOf);
            again.RootElement.GetProperty("analogs").EnumerateArray().ShouldAllBe(a => a.GetProperty("completedAt").GetDateTimeOffset() < asOf);

            var later = await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
                .Where(i => i.ProjectId == _fixture.Demo.ProjectId && i.IsEligible && i.CompletedAt >= asOf).Select(i => i.Id).FirstAsync(Ct));
            var rejected = await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo, $"/{id}/recalculate"), _fixture.Demo.Token, new { forced = new[] { later } });
            rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            using var problem = await rejected.ReadJsonAsync();
            problem.RootElement.GetProperty("errors").GetProperty("forced").EnumerateArray().Select(e => e.GetString()).ShouldBe(["completed_after_as_of"]);
        }
        finally
        {
            _fixture.Factory.Time.Set(null);
        }
    }

    // ---- 24. privacy of the data ------------------------------------------------------------------------------------------------

    private static readonly string[] ForbiddenNames = ["assignee", "primaryperson", "personid", "accountid", "email", "reporter"];

    private static IEnumerable<string> PropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    yield return property.Name;
                    foreach (var inner in PropertyNames(property.Value))
                    {
                        yield return inner;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var inner in PropertyNames(item))
                    {
                        yield return inner;
                    }
                }

                break;
        }
    }

    [DockerFact]
    public async Task Responses_NeverCarryAPerson_AndTheLogsAndAuditNeverCarryTheText()
    {
        var mark = _fixture.Factory.Logs.Mark();
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token, ExportRequest(PrivateTitle, PrivateDescription));
        var id = created.RootElement.GetProperty("id").GetGuid();
        var firstAnalog = created.RootElement.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();
        using var revised = await RecalculateAsync(
            _fixture.Demo,
            _fixture.Demo.Token,
            id,
            new { excluded = new[] { new { issueId = firstAnalog, reason = "otherTechnology", note = PrivateNote } } });

        var search = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q=export", _fixture.Demo.Token);
        using var searched = await search.ReadJsonAsync();
        var details = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/{firstAnalog}", _fixture.Demo.Token);
        using var detailed = await details.ReadJsonAsync();
        var list = await SendAsync(HttpMethod.Get, ForecastsUrl(_fixture.Demo), _fixture.Demo.Token);
        using var listed = await list.ReadJsonAsync();

        foreach (var (name, document) in new[] { ("created", created), ("revised", revised), ("searched", searched), ("detailed", detailed), ("listed", listed) })
        {
            var names = PropertyNames(document.RootElement).Select(n => n.ToLowerInvariant()).ToArray();
            foreach (var forbidden in ForbiddenNames)
            {
                names.ShouldNotContain(n => n.Contains(forbidden, StringComparison.Ordinal), $"{name} must not have a member like '{forbidden}'");
            }
        }

        // The log of the application: nothing of the text of the issue or of the note.
        _fixture.Factory.Logs.EventsSince(mark).ShouldNotContainSecrets(
            ("title", PrivateTitle),
            ("description", PrivateDescription),
            ("title word", "Zebra-Private-Project"),
            ("note", PrivateNote));

        // The audit log: the outcome and the ids, never the text.
        var audit = await _fixture.QueryAsync(db => db.AuditLog.AsNoTracking()
            .Where(entry => entry.TargetType == "prediction" && entry.TargetId == id.ToString())
            .OrderBy(entry => entry.Id).ToListAsync(Ct));
        audit.Select(entry => entry.Action).ShouldBe([AuditActions.PredictionCreated, AuditActions.AnalogExcluded, AuditActions.PredictionRecalculated]);
        var text = JsonSerializer.Serialize(audit.Select(entry => entry.Details));
        text.ShouldNotContain("Zebra");
        text.ShouldNotContain("quokka");
        text.ShouldNotContain("7731");
        text.ShouldNotContain("note");
        audit.ShouldAllBe(entry => entry.ProjectId == _fixture.Demo.ProjectId);
    }

    // ---- 25. search and details -----------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Search_ByKey_FindsUsableIssuesWhoseKeyStartsWithIt()
    {
        var eligible = Truth.Eligible("DEMO").Select(truth => truth.Key).ToHashSet(StringComparer.Ordinal);

        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q=DEMO-1", _fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        var items = json.RootElement.EnumerateArray().ToArray();
        items.Length.ShouldBeInRange(1, 10);
        items.ShouldAllBe(i => i.GetProperty("key").GetString()!.StartsWith("DEMO-1", StringComparison.Ordinal));
        items.ShouldAllBe(i => eligible.Contains(i.GetProperty("key").GetString()!));
        foreach (var item in items)
        {
            item.GetProperty("targetMinutes").GetInt32().ShouldBe(Truth.Of("DEMO").ByKey(item.GetProperty("key").GetString()!).TargetMinutes!.Value);
            item.GetProperty("url").GetString().ShouldNotBeNullOrEmpty();
        }

        // The exact key comes first, when that issue is usable.
        if (eligible.Contains("DEMO-1"))
        {
            items[0].GetProperty("key").GetString().ShouldBe("DEMO-1");
        }
    }

    [DockerFact]
    public async Task Search_ByWord_FindsOnlyUsableIssues_AndHonoursTheLimit()
    {
        var eligible = Truth.Eligible("DEMO").Select(truth => truth.Key).ToHashSet(StringComparer.Ordinal);

        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q={Uri.EscapeDataString("експорт")}&limit=7", _fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        var items = json.RootElement.EnumerateArray().ToArray();
        items.Length.ShouldBeInRange(1, 7);
        items.ShouldAllBe(i => eligible.Contains(i.GetProperty("key").GetString()!));
        items.ShouldAllBe(i => i.GetProperty("title").GetString()!.Contains("експорт", StringComparison.OrdinalIgnoreCase));
    }

    [DockerTheory]
    [InlineData("a", "too_short")]
    [InlineData("", "required")]
    public async Task Search_TooShortQuery_IsAValidationError(string q, string code)
    {
        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q={q}", _fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var json = await response.ReadJsonAsync();
        Code(json).ShouldBe("validation.failed");
        json.RootElement.GetProperty("errors").GetProperty("q").EnumerateArray().Select(e => e.GetString()).ShouldContain(code);
    }

    [DockerFact]
    public async Task GetIssue_OfDemo_AgreesWithTheTruth_AndHasNoTimeline()
    {
        var key = Truth.Eligible("DEMO").First(truth => truth.TargetSource == Planner.Domain.Issues.TargetSource.Worklog).Key;
        var found = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/search?q={key}&limit=1", _fixture.Demo.Token);
        using var foundJson = await found.ReadJsonAsync();
        var id = foundJson.RootElement[0].GetProperty("issueId").GetGuid();
        foundJson.RootElement[0].GetProperty("key").GetString().ShouldBe(key);

        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/{id}", _fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        var root = json.RootElement;
        root.GetProperty("key").GetString().ShouldBe(key);
        var expected = Truth.Of("DEMO").ByKey(key);
        root.GetProperty("targetMinutes").GetInt32().ShouldBe(expected.TargetMinutes!.Value);
        root.GetProperty("targetSource").GetString().ShouldBe("worklog");
        root.GetProperty("timeSpentMinutes").GetInt32().ShouldBe(expected.TargetMinutes!.Value);
        root.GetProperty("description").GetString()!.Length.ShouldBeLessThanOrEqualTo(4000);

        // There is no timeline, no episodes and no status of any kind any more (plan 13).
        foreach (var gone in new[] { "timeline", "episodes", "activeMinutes", "reopened" })
        {
            root.TryGetProperty(gone, out _).ShouldBeFalse(gone);
        }
    }

    [DockerFact]
    public async Task GetIssue_OfAnIssueThatCannotBeAnAnalog_IsIssueNotFound()
    {
        var ineligibleKey = Truth.Completed("DEMO").First(truth => truth.Category != Planner.Infrastructure.Trackers.Fake.Data.FakeIssueCategory.Eligible).Key;
        var id = await _fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == _fixture.Demo.ProjectId && i.ExternalKey == ineligibleKey).Select(i => i.Id).SingleAsync(Ct));

        foreach (var url in new[]
                 {
                     $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/{id}",
                     $"/api/v1/projects/{_fixture.Demo.ProjectId}/issues/{Guid.NewGuid()}",
                     $"/api/v1/projects/{_fixture.Small.ProjectId}/issues/{id}",
                 })
        {
            var token = url.Contains(_fixture.Small.ProjectId.ToString(), StringComparison.Ordinal) ? _fixture.Small.Token : _fixture.Demo.Token;
            var response = await SendAsync(HttpMethod.Get, url, token);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, url);
            using var json = await response.ReadJsonAsync();
            Code(json).ShouldBe("issue.not_found");
        }
    }

    // ---- 26. validation: a request for every code ---------------------------------------------------------------------------------

    public static TheoryData<string, string, string, string> InvalidCreateBodies() => new()
    {
        { "{}", "title", "required", "title missing" },
        { """{ "title": "t" }""", "issueType", "required", "type missing" },
        { """{ "title": "t", "issueType": "  " }""", "issueType", "required", "type blank" },
        { """{ "title": "   " }""", "title", "required", "title blank" },
        { """{ "title": "TITLE301" }""", "title", "too_long", "title too long" },
        { """{ "title": "t", "description": "DESC20001" }""", "description", "too_long", "description too long" },
        { """{ "title": "t", "issueType": "TYPE101" }""", "issueType", "too_long", "type too long" },
        { """{ "title": "t", "components": ["a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q","r","s","t","u"] }""", "components", "too_many", "21 components" },
        { """{ "title": "t", "components": ["ITEM101"] }""", "components", "item_too_long", "component too long" },
        { """{ "title": "t", "labels": ["a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q","r","s","t","u"] }""", "labels", "too_many", "21 labels" },
        { """{ "title": "t", "labels": ["ITEM101"] }""", "labels", "item_too_long", "label too long" },
        { """{ "title": "t", "userEstimateMinutes": 0 }""", "userEstimateMinutes", "out_of_range", "estimate 0" },
        { """{ "title": "t", "userEstimateMinutes": 600001 }""", "userEstimateMinutes", "out_of_range", "estimate too large" },
        { """{ "title": "t", "userEstimateMinutes": "five" }""", "userEstimateMinutes", "invalid_format", "estimate not a number" },
    };

    private static string Expand(string body) => body
        .Replace("TITLE301", new string('a', 301), StringComparison.Ordinal)
        .Replace("DESC20001", new string('d', 20_001), StringComparison.Ordinal)
        .Replace("TYPE101", new string('y', 101), StringComparison.Ordinal)
        .Replace("ITEM101", new string('i', 101), StringComparison.Ordinal);

    [DockerTheory]
    [MemberData(nameof(InvalidCreateBodies))]
    public async Task CreateForecast_InvalidBody_ReportsTheFieldAndTheCode(string body, string field, string code, string description)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ForecastsUrl(_fixture.Demo)) { Content = new StringContent(Expand(body), System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _fixture.Demo.Token);

        var response = await _fixture.Demo.Client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, description);
        using var json = await response.ReadJsonAsync();
        Code(json).ShouldBe("validation.failed");
        json.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldContain(code, description);
    }

    [Trait("UC", "UC-03")]
    [DockerFact]
    public async Task Recalculate_InvalidBodies_ReportTheFieldAndTheCode()
    {
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();
        var issue = created.RootElement.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();

        var cases = new (object Body, string Field, string Code)[]
        {
            (new { forced = new[] { Guid.NewGuid() } }, "forced", "not_found"),
            (new { forced = new[] { issue, issue } }, "forced", "duplicate"),
            (new { forced = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray() }, "forced", "too_many"),
            (new { excluded = new[] { new { issueId = issue, reason = "bogus", note = (string?)null } } }, "excluded", "invalid"),
            (new { excluded = new[] { new { issueId = issue, reason = "other_technology", note = (string?)null } } }, "excluded", "invalid"),
            (new { excluded = new[] { new { issueId = issue, reason = "too_old", note = (string?)null } } }, "excluded", "invalid"),
            (new { excluded = new[] { new { issueId = issue, reason = "other", note = new string('n', 501) } } }, "excluded", "too_long"),
            (new { excluded = new[] { new { issueId = issue, reason = "other", note = (string?)null }, new { issueId = issue, reason = "other", note = (string?)null } } }, "excluded", "duplicate"),
            (new { userEstimateMinutes = 0 }, "userEstimateMinutes", "out_of_range"),
        };

        foreach (var (body, field, code) in cases)
        {
            var response = await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo, $"/{id}/recalculate"), _fixture.Demo.Token, body);

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"{field}: {code}");
            using var json = await response.ReadJsonAsync();
            json.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldContain(code, $"{field}: {code}");
        }

        // Nothing of it changed the forecast.
        JsonNode.Parse(await GetRawAsync(_fixture.Demo, _fixture.Demo.Token, id))!["revision"]!.GetValue<int>().ShouldBe(1);
    }

    [Trait("UC", "UC-03")]
    [DockerTheory]
    [InlineData("""{ "excluded": [null] }""", "excluded", "invalid")]
    [InlineData("""{ "excluded": [null, null] }""", "excluded", "invalid")]
    [InlineData("""{ "forced": [null] }""", "forced[0]", "invalid_format")]
    [InlineData("""{ "excluded": [{ "issueId": null }] }""", "excluded[0].issueId", "invalid_format")]
    public async Task Recalculate_ANullElementOfAList_IsAValidationErrorOfThatField(string body, string field, string code)
    {
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();

        var response = await SendAsync(HttpMethod.Post, ForecastsUrl(_fixture.Demo, $"/{id}/recalculate"), _fixture.Demo.Token, JsonNode.Parse(body));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        using var json = await response.ReadJsonAsync();
        Code(json).ShouldBe("validation.failed");
        json.RootElement.GetProperty("errors").TryGetProperty(field, out var codes).ShouldBeTrue(json.RootElement.GetRawText());
        codes.EnumerateArray().Select(e => e.GetString()).ShouldContain(code);
        JsonNode.Parse(await GetRawAsync(_fixture.Demo, _fixture.Demo.Token, id))!["revision"]!.GetValue<int>().ShouldBe(1);
    }

    [Trait("UC", "UC-03")]
    [DockerFact]
    public async Task Recalculate_ANullElementAmongExclusions_ReportsInvalid()
    {
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();
        var issue = created.RootElement.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();

        var response = await SendAsync(
            HttpMethod.Post,
            ForecastsUrl(_fixture.Demo, $"/{id}/recalculate"),
            _fixture.Demo.Token,
            JsonNode.Parse($$"""{ "excluded": [{ "issueId": "{{issue}}" }, null, null] }"""));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("errors").GetProperty("excluded").EnumerateArray().Select(e => e.GetString()).ShouldBe(["invalid"]);
    }

    [DockerFact]
    public async Task CreateForecast_ANullComponentOrLabel_IsLeftOut()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            ForecastsUrl(_fixture.Demo),
            _fixture.Demo.Token,
            JsonNode.Parse("""{ "title": "Null items", "issueType": "Story", "components": [null], "labels": [null, "Backend"] }"""));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        using var json = await response.ReadJsonAsync();
        var input = json.RootElement.GetProperty("input");
        input.GetProperty("components").GetArrayLength().ShouldBe(0);
        input.GetProperty("labels").EnumerateArray().Select(label => label.GetString()).ShouldBe(["backend"]);
    }

    [Trait("UC", "UC-03")]
    [DockerFact]
    public async Task Recalculate_UnknownIdsInExcluded_AreIgnored_AndANewRevisionIsMade()
    {
        using var created = await CreateAsync(_fixture.Demo, _fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();

        using var revised = await RecalculateAsync(
            _fixture.Demo,
            _fixture.Demo.Token,
            id,
            new
            {
                excluded = new[] { new { issueId = Guid.NewGuid(), reason = "anomaly", note = (string?)null } },
                userEstimateMinutes = 300,
            });

        revised.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
        revised.RootElement.GetProperty("p50Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p50Minutes").GetInt32());
    }
}
