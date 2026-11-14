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
public class ForecastApiTests(ForecastFixture fixture)
{
    private const string PrivateTitle = "Export download csv archive for the Zebra-Private-Project";
    private const string PrivateDescription = "Confidential description with the word quokkaquokka in it";
    private const string PrivateNote = "a very private note about the anomaly 7731";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A new issue in the theme "export": the component, labels and words are those of Themes.cs.
    private static object ExportRequest(string title = "Export download csv archive dump", string? description = null, int? estimate = 300) => new
    {
        title,
        description,
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        complexity = 5,
        userEstimateMinutes = estimate,
    };

    private static string ForecastsUrl(SyncWorld world, string suffix = "") => $"/api/v1/projects/{world.ProjectId}/forecasts{suffix}";

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? token, object? body = null)
        => SyncWorld.SendAsync(fixture.Demo.Client, method, url, token, body);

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

        var response = await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo), fixture.Demo.Token, ExportRequest());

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
        root.GetProperty("source").GetString().ShouldBe("simple");
        root.GetProperty("z").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("breakdown").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("calibration").GetProperty("applied").GetBoolean().ShouldBeFalse();
        root.GetProperty("model").GetProperty("engine").GetString().ShouldBe("simple");
        root.GetProperty("model").GetProperty("version").GetString().ShouldBe("simple-1.0");
        root.GetProperty("nominalCoverage").GetDouble().ShouldBe(0.7);
        root.GetProperty("abstain").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("previous").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("risk").GetProperty("level").GetString().ShouldBeOneOf("low", "medium", "high");
        root.GetProperty("input").GetProperty("issueType").GetString().ShouldBe("story");

        var asOf = root.GetProperty("asOf").GetDateTimeOffset();
        var analogs = root.GetProperty("analogs").EnumerateArray().ToArray();
        analogs.Length.ShouldBe(10);
        analogs.Sum(a => a.GetProperty("weight").GetDouble()).ShouldBe(1.0, 1e-9);

        var themed = 0;
        foreach (var analog in analogs)
        {
            var key = analog.GetProperty("key").GetString()!;
            var fact = truth.ByKey(key);
            analog.GetProperty("activeMinutes").GetInt32().ShouldBe(fact.ActiveMinutes, key);
            analog.GetProperty("completedAt").GetDateTimeOffset().ShouldBeLessThan(asOf, key);
            analog.GetProperty("url").GetString().ShouldNotBeNullOrEmpty();
            if (fact.Theme == "export")
            {
                themed++;
                analog.GetProperty("whySimilar").EnumerateArray()
                    .Any(reason => reason.GetProperty("code").GetString() == "sharedComponent" && reason.GetProperty("value").GetString() == "export")
                    .ShouldBeTrue($"{key} is of the theme and shares the component");
            }
        }

        themed.ShouldBeGreaterThanOrEqualTo(7, "at least 7 of the 10 analogs come from the theme of the request");
    }

    // ---- 20. refusals -----------------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task CreateForecast_OnSmall_RefusesWithTooFewIssues()
    {
        using var json = await CreateAsync(fixture.Small, fixture.Small.Token);
        var root = json.RootElement;

        root.GetProperty("status").GetString().ShouldBe("abstained");
        root.GetProperty("p50Minutes").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("source").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("confidence").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("risk").ValueKind.ShouldBe(JsonValueKind.Null);
        root.GetProperty("analogs").GetArrayLength().ShouldBe(0);
        root.GetProperty("effectiveAnalogCount").GetDouble().ShouldBe(0);

        var abstain = root.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("tooFewIssues");
        abstain.GetProperty("usableIssueCount").GetInt32().ShouldBe(Truth.Eligible("SMALL").Count);
        abstain.GetProperty("requiredIssueCount").GetInt32().ShouldBe(20);
        var nearest = abstain.GetProperty("nearest").EnumerateArray().ToArray();
        nearest.Length.ShouldBeInRange(1, 5);
        nearest.Select(n => n.GetProperty("similarity").GetDouble()).ShouldBe(nearest.Select(n => n.GetProperty("similarity").GetDouble()).OrderDescending());
        nearest.Select(n => n.GetProperty("rank").GetInt32()).ShouldBe(Enumerable.Range(1, nearest.Length));
    }

    [DockerFact]
    public async Task CreateForecast_OnAProjectWithoutHistory_RefusesWithNoHistory()
    {
        using var json = await CreateAsync(fixture.NoHistory, fixture.NoHistory.Token);

        json.RootElement.GetProperty("status").GetString().ShouldBe("abstained");
        var abstain = json.RootElement.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("noHistory");
        abstain.GetProperty("usableIssueCount").GetInt32().ShouldBe(0);
        abstain.GetProperty("nearest").GetArrayLength().ShouldBe(0);
    }

    [DockerFact]
    public async Task Recalculate_ExcludingEnoughIssues_EndsInATooFewIssuesRefusal()
    {
        // A project of its own: the minimum is raised to the largest value the validation allows, straight through the aggregate.
        var world = await SyncWorld.SetUpAsync(fixture.Factory, "DEMO");
        using (var statuses = await world.GetJsonAsync("/statuses"))
        {
            var roles = statuses.RootElement.EnumerateArray().Where(s => s.GetProperty("inWorkflow").GetBoolean())
                .Select(s => new { statusId = s.GetProperty("id").GetGuid(), role = s.GetProperty("suggestedRole").GetString() }).ToArray();
            (await world.SendAsync(HttpMethod.Put, "/status-mapping", new { statuses = roles })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await world.StartSyncAcceptedAsync("full");
        await fixture.ChangeProjectAsync(world.ProjectId, project =>
            project.ChangeForecastParameters(ForecastParameters.Default with { NMin = 500 }, DateTimeOffset.UtcNow).ShouldBeTrue());

        using var created = await CreateAsync(world, world.Token);
        created.RootElement.GetProperty("status").GetString().ShouldBe("ok");
        var id = created.RootElement.GetProperty("id").GetGuid();

        var eligible = await fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == world.ProjectId && i.IsEligible)
            .OrderBy(i => i.ExternalKey).Select(i => i.Id).ToListAsync(Ct));
        eligible.Count.ShouldBe(Truth.Eligible("DEMO").Count);

        using var refused = await RecalculateAsync(
            world,
            world.Token,
            id,
            new { excluded = eligible.Take(141).Select(issueId => new { issueId, reason = "other", note = (string?)null }).ToArray() });

        refused.RootElement.GetProperty("status").GetString().ShouldBe("abstained");
        refused.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
        var abstain = refused.RootElement.GetProperty("abstain");
        abstain.GetProperty("reason").GetString().ShouldBe("tooFewIssues");
        abstain.GetProperty("usableIssueCount").GetInt32().ShouldBe(eligible.Count - 141);
        abstain.GetProperty("usableIssueCount").GetInt32().ShouldBe(499);
        abstain.GetProperty("requiredIssueCount").GetInt32().ShouldBe(500);
        refused.RootElement.GetProperty("previous").GetProperty("p50Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p50Minutes").GetInt32());

        // GET gives the same answer.
        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(world, world.Token, id)), JsonNode.Parse(refused.RootElement.GetRawText())).ShouldBeTrue();
    }

    // ---- 21. recalculation ---------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Recalculate_ExclusionHintAndForcedIssue_ChangeTheNumbers_AndGetReturnsTheSameJson()
    {
        using var created = await CreateAsync(fixture.Demo, fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();
        var analogs = created.RootElement.GetProperty("analogs").EnumerateArray().ToArray();
        var first = analogs[0].GetProperty("issueId").GetGuid();
        var second = analogs[1].GetProperty("issueId").GetGuid();
        var secondWeight = analogs[1].GetProperty("weight").GetDouble();
        var shown = analogs.Select(a => a.GetProperty("issueId").GetGuid()).ToHashSet();
        var outsider = (await fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == fixture.Demo.ProjectId && i.IsEligible).Select(i => i.Id).ToListAsync(Ct))).First(issue => !shown.Contains(issue));

        using var revised = await RecalculateAsync(
            fixture.Demo,
            fixture.Demo.Token,
            id,
            new
            {
                excluded = new[] { new { issueId = first, reason = "anomaly", note = "one-off" } },
                weightHints = new[] { new { issueId = second, hint = "more" } },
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

        var revisedAnalogs = root.GetProperty("analogs").EnumerateArray().ToArray();
        var excluded = revisedAnalogs.Single(a => a.GetProperty("issueId").GetGuid() == first);
        excluded.GetProperty("excluded").GetBoolean().ShouldBeTrue();
        excluded.GetProperty("weight").GetDouble().ShouldBe(0.0);
        excluded.GetProperty("exclusionReason").GetString().ShouldBe("anomaly");
        excluded.GetProperty("exclusionNote").GetString().ShouldBe("one-off");

        // The next issue by distance takes the place, and the one the user added is flagged.
        revisedAnalogs.Length.ShouldBe(12);
        revisedAnalogs.Single(a => a.GetProperty("issueId").GetGuid() == outsider).GetProperty("addedManually").GetBoolean().ShouldBeTrue();
        revisedAnalogs.Sum(a => a.GetProperty("weight").GetDouble()).ShouldBe(1.0, 1e-9);
        var hinted = revisedAnalogs.Single(a => a.GetProperty("issueId").GetGuid() == second);
        hinted.GetProperty("hint").GetString().ShouldBe("more");
        hinted.GetProperty("weight").GetDouble().ShouldBeGreaterThan(secondWeight);

        // Reading it back is the same JSON as the answer of the recalculation.
        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(fixture.Demo, fixture.Demo.Token, id)), JsonNode.Parse(root.GetRawText())).ShouldBeTrue();

        // The complete state, empty: every action is cancelled and the numbers of the first revision are back.
        using var cancelled = await RecalculateAsync(fixture.Demo, fixture.Demo.Token, id, new { userEstimateMinutes = 300 });
        var back = cancelled.RootElement;
        back.GetProperty("revision").GetInt32().ShouldBe(3);
        foreach (var name in new[] { "p15Minutes", "p50Minutes", "p85Minutes" })
        {
            back.GetProperty(name).GetInt32().ShouldBe(created.RootElement.GetProperty(name).GetInt32(), name);
        }

        back.GetProperty("analogs").EnumerateArray().Select(a => a.GetProperty("issueId").GetGuid())
            .ShouldBe(analogs.Select(a => a.GetProperty("issueId").GetGuid()));
        back.GetProperty("analogs").EnumerateArray().ShouldAllBe(a => !a.GetProperty("excluded").GetBoolean() && !a.GetProperty("addedManually").GetBoolean() && a.GetProperty("hint").GetString() == "normal");
        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(fixture.Demo, fixture.Demo.Token, id)), JsonNode.Parse(back.GetRawText())).ShouldBeTrue();
    }

    [DockerFact]
    public async Task Create_GetAndList_AgreeOnTheSameForecast()
    {
        using var created = await CreateAsync(fixture.Demo, fixture.Demo.Token, ExportRequest("Export the quarterly archive"));
        var id = created.RootElement.GetProperty("id").GetGuid();

        JsonNode.DeepEquals(JsonNode.Parse(await GetRawAsync(fixture.Demo, fixture.Demo.Token, id)), JsonNode.Parse(created.RootElement.GetRawText())).ShouldBeTrue();

        var list = await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo) + "?page=1&pageSize=100", fixture.Demo.Token);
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
        (await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo), null, ExportRequest())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo), null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo, $"/{Guid.NewGuid()}"), null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q=ab", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task Forecasts_OfAProjectOfSomebodyElse_AreProjectNotFound()
    {
        var token = fixture.Stranger.AccessToken;
        var calls = new[]
        {
            await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo), token, ExportRequest()),
            await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo), token),
            await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo, $"/{Guid.NewGuid()}"), token),
            await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo, $"/{Guid.NewGuid()}/recalculate"), token, new { }),
            await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q=ab", token),
            await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/{Guid.NewGuid()}", token),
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
        using var byDeveloper = await CreateAsync(fixture.Demo, fixture.Developer.AccessToken);
        using var byLead = await CreateAsync(fixture.Demo, fixture.Demo.Token);
        var developerForecast = byDeveloper.RootElement.GetProperty("id").GetGuid();
        var leadForecast = byLead.RootElement.GetProperty("id").GetGuid();

        foreach (var (token, foreign) in new[] { (fixture.Demo.Token, developerForecast), (fixture.Developer.AccessToken, leadForecast) })
        {
            var read = await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo, $"/{foreign}"), token);
            read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            using (var json = await read.ReadJsonAsync())
            {
                Code(json).ShouldBe("forecast.not_found");
            }

            var recalculate = await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo, $"/{foreign}/recalculate"), token, new { });
            recalculate.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            using var recalculated = await recalculate.ReadJsonAsync();
            Code(recalculated).ShouldBe("forecast.not_found");
        }

        // Each list holds the author's own forecasts only.
        foreach (var (token, own, foreign) in new[] { (fixture.Demo.Token, leadForecast, developerForecast), (fixture.Developer.AccessToken, developerForecast, leadForecast) })
        {
            var list = await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo) + "?pageSize=100", token);
            using var json = await list.ReadJsonAsync();
            var ids = json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToArray();
            ids.ShouldContain(own);
            ids.ShouldNotContain(foreign);
        }

        // And the foreign forecast was not touched.
        JsonNode.Parse(await GetRawAsync(fixture.Demo, fixture.Developer.AccessToken, developerForecast))!["revision"]!.GetValue<int>().ShouldBe(1);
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

        fixture.Factory.Time.Set(asOf);
        try
        {
            using var json = await CreateAsync(fixture.Demo, fixture.Demo.Token);
            var root = json.RootElement;

            root.GetProperty("asOf").GetDateTimeOffset().ShouldBe(asOf);
            root.GetProperty("analogs").EnumerateArray()
                .ShouldAllBe(a => a.GetProperty("completedAt").GetDateTimeOffset() < asOf);
            var id = root.GetProperty("id").GetGuid();
            var usable = await fixture.QueryAsync(db => db.Predictions.AsNoTracking().Where(p => p.Id == id).Select(p => p.UsableIssueCount).SingleAsync(Ct));
            usable.ShouldBe(before);

            // A recalculation made today keeps the moment of the forecast: nothing newer gets in, and an issue completed later cannot be added.
            fixture.Factory.Time.Set(null);
            using var again = await RecalculateAsync(fixture.Demo, fixture.Demo.Token, id, new { });
            again.RootElement.GetProperty("asOf").GetDateTimeOffset().ShouldBe(asOf);
            again.RootElement.GetProperty("analogs").EnumerateArray().ShouldAllBe(a => a.GetProperty("completedAt").GetDateTimeOffset() < asOf);

            var later = await fixture.QueryAsync(db => db.Issues.AsNoTracking()
                .Where(i => i.ProjectId == fixture.Demo.ProjectId && i.IsEligible && i.CompletedAt >= asOf).Select(i => i.Id).FirstAsync(Ct));
            var rejected = await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo, $"/{id}/recalculate"), fixture.Demo.Token, new { forced = new[] { later } });
            rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            using var problem = await rejected.ReadJsonAsync();
            problem.RootElement.GetProperty("errors").GetProperty("forced").EnumerateArray().Select(e => e.GetString()).ShouldBe(["completed_after_as_of"]);
        }
        finally
        {
            fixture.Factory.Time.Set(null);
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
        var mark = fixture.Factory.Logs.Mark();
        using var created = await CreateAsync(fixture.Demo, fixture.Demo.Token, ExportRequest(PrivateTitle, PrivateDescription));
        var id = created.RootElement.GetProperty("id").GetGuid();
        var firstAnalog = created.RootElement.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();
        using var revised = await RecalculateAsync(
            fixture.Demo,
            fixture.Demo.Token,
            id,
            new { excluded = new[] { new { issueId = firstAnalog, reason = "otherTechnology", note = PrivateNote } } });

        var search = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q=export", fixture.Demo.Token);
        using var searched = await search.ReadJsonAsync();
        var details = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/{firstAnalog}", fixture.Demo.Token);
        using var detailed = await details.ReadJsonAsync();
        var list = await SendAsync(HttpMethod.Get, ForecastsUrl(fixture.Demo), fixture.Demo.Token);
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
        fixture.Factory.Logs.EventsSince(mark).ShouldNotContainSecrets(
            ("title", PrivateTitle),
            ("description", PrivateDescription),
            ("title word", "Zebra-Private-Project"),
            ("note", PrivateNote));

        // The audit log: the outcome and the ids, never the text.
        var audit = await fixture.QueryAsync(db => db.AuditLog.AsNoTracking()
            .Where(entry => entry.TargetType == "prediction" && entry.TargetId == id.ToString())
            .OrderBy(entry => entry.Id).ToListAsync(Ct));
        audit.Select(entry => entry.Action).ShouldBe([AuditActions.PredictionCreated, AuditActions.AnalogExcluded, AuditActions.PredictionRecalculated]);
        var text = JsonSerializer.Serialize(audit.Select(entry => entry.Details));
        text.ShouldNotContain("Zebra");
        text.ShouldNotContain("quokka");
        text.ShouldNotContain("7731");
        text.ShouldNotContain("note");
        audit.ShouldAllBe(entry => entry.ProjectId == fixture.Demo.ProjectId);
    }

    // ---- 25. search and details -----------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Search_ByKey_FindsUsableIssuesWhoseKeyStartsWithIt()
    {
        var eligible = Truth.Eligible("DEMO").Select(truth => truth.Key).ToHashSet(StringComparer.Ordinal);

        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q=DEMO-1", fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        var items = json.RootElement.EnumerateArray().ToArray();
        items.Length.ShouldBeInRange(1, 10);
        items.ShouldAllBe(i => i.GetProperty("key").GetString()!.StartsWith("DEMO-1", StringComparison.Ordinal));
        items.ShouldAllBe(i => eligible.Contains(i.GetProperty("key").GetString()!));
        foreach (var item in items)
        {
            item.GetProperty("activeMinutes").GetInt32().ShouldBe(Truth.Of("DEMO").ByKey(item.GetProperty("key").GetString()!).ActiveMinutes);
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

        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q={Uri.EscapeDataString("експорт")}&limit=7", fixture.Demo.Token);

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
        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q={q}", fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var json = await response.ReadJsonAsync();
        Code(json).ShouldBe("validation.failed");
        json.RootElement.GetProperty("errors").GetProperty("q").EnumerateArray().Select(e => e.GetString()).ShouldContain(code);
    }

    [DockerFact]
    public async Task GetIssue_OfDemo_AgreesWithTheTruth_AndTheRolesOfTheMapping()
    {
        var key = Truth.Eligible("DEMO").First(truth => truth.UsesHistoricalStatus).Key;
        var found = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/search?q={key}&limit=1", fixture.Demo.Token);
        using var foundJson = await found.ReadJsonAsync();
        var id = foundJson.RootElement[0].GetProperty("issueId").GetGuid();
        foundJson.RootElement[0].GetProperty("key").GetString().ShouldBe(key);

        var response = await SendAsync(HttpMethod.Get, $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/{id}", fixture.Demo.Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        var root = json.RootElement;
        root.GetProperty("key").GetString().ShouldBe(key);
        root.GetProperty("activeMinutes").GetInt32().ShouldBe(Truth.Of("DEMO").ByKey(key).ActiveMinutes);
        root.GetProperty("description").GetString()!.Length.ShouldBeLessThanOrEqualTo(4000);
        root.GetProperty("episodes").GetInt32().ShouldBeGreaterThan(0);

        using var statuses = await fixture.Demo.GetJsonAsync("/statuses");
        var roleByName = statuses.RootElement.EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("role").GetString()!);
        var timeline = root.GetProperty("timeline").EnumerateArray().ToArray();
        timeline.Length.ShouldBeGreaterThan(0);
        foreach (var item in timeline)
        {
            roleByName.TryGetValue(item.GetProperty("statusName").GetString()!, out var role).ShouldBeTrue("every status of the timeline is a status of the project");
            item.GetProperty("role").GetString().ShouldBe(role);
        }

        timeline.Select(i => i.GetProperty("startAt").GetDateTimeOffset()).ShouldBe(timeline.Select(i => i.GetProperty("startAt").GetDateTimeOffset()).Order());
    }

    [DockerFact]
    public async Task GetIssue_OfAnIssueThatCannotBeAnAnalog_IsIssueNotFound()
    {
        var ineligibleKey = Truth.Completed("DEMO").First(truth => truth.Category != Planner.Infrastructure.Trackers.Fake.Data.FakeIssueCategory.Eligible).Key;
        var id = await fixture.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == fixture.Demo.ProjectId && i.ExternalKey == ineligibleKey).Select(i => i.Id).SingleAsync(Ct));

        foreach (var url in new[]
                 {
                     $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/{id}",
                     $"/api/v1/projects/{fixture.Demo.ProjectId}/issues/{Guid.NewGuid()}",
                     $"/api/v1/projects/{fixture.Small.ProjectId}/issues/{id}",
                 })
        {
            var token = url.Contains(fixture.Small.ProjectId.ToString(), StringComparison.Ordinal) ? fixture.Small.Token : fixture.Demo.Token;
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
        { """{ "title": "   " }""", "title", "required", "title blank" },
        { """{ "title": "TITLE301" }""", "title", "too_long", "title too long" },
        { """{ "title": "t", "description": "DESC20001" }""", "description", "too_long", "description too long" },
        { """{ "title": "t", "issueType": "TYPE101" }""", "issueType", "too_long", "type too long" },
        { """{ "title": "t", "components": ["a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q","r","s","t","u"] }""", "components", "too_many", "21 components" },
        { """{ "title": "t", "components": ["ITEM101"] }""", "components", "item_too_long", "component too long" },
        { """{ "title": "t", "labels": ["a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q","r","s","t","u"] }""", "labels", "too_many", "21 labels" },
        { """{ "title": "t", "labels": ["ITEM101"] }""", "labels", "item_too_long", "label too long" },
        { """{ "title": "t", "complexity": 0 }""", "complexity", "out_of_range", "complexity 0" },
        { """{ "title": "t", "complexity": 11 }""", "complexity", "out_of_range", "complexity 11" },
        { """{ "title": "t", "userEstimateMinutes": 0 }""", "userEstimateMinutes", "out_of_range", "estimate 0" },
        { """{ "title": "t", "userEstimateMinutes": 600001 }""", "userEstimateMinutes", "out_of_range", "estimate too large" },
        { """{ "title": "t", "complexity": "five" }""", "complexity", "invalid_format", "complexity not a number" },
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
        var request = new HttpRequestMessage(HttpMethod.Post, ForecastsUrl(fixture.Demo)) { Content = new StringContent(Expand(body), System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", fixture.Demo.Token);

        var response = await fixture.Demo.Client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, description);
        using var json = await response.ReadJsonAsync();
        Code(json).ShouldBe("validation.failed");
        json.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldContain(code, description);
    }

    [DockerFact]
    public async Task Recalculate_InvalidBodies_ReportTheFieldAndTheCode()
    {
        using var created = await CreateAsync(fixture.Demo, fixture.Demo.Token);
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
            (new { weightHints = new[] { new { issueId = issue, hint = "heavy" } } }, "weightHints", "invalid"),
            (new { weightHints = new[] { new { issueId = issue, hint = "less" }, new { issueId = issue, hint = "more" } } }, "weightHints", "duplicate"),
            (new { userEstimateMinutes = 0 }, "userEstimateMinutes", "out_of_range"),
        };

        foreach (var (body, field, code) in cases)
        {
            var response = await SendAsync(HttpMethod.Post, ForecastsUrl(fixture.Demo, $"/{id}/recalculate"), fixture.Demo.Token, body);

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"{field}: {code}");
            using var json = await response.ReadJsonAsync();
            json.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldContain(code, $"{field}: {code}");
        }

        // Nothing of it changed the forecast.
        JsonNode.Parse(await GetRawAsync(fixture.Demo, fixture.Demo.Token, id))!["revision"]!.GetValue<int>().ShouldBe(1);
    }

    [DockerFact]
    public async Task Recalculate_UnknownIdsInExcludedAndHints_AreIgnored_AndANewRevisionIsMade()
    {
        using var created = await CreateAsync(fixture.Demo, fixture.Demo.Token);
        var id = created.RootElement.GetProperty("id").GetGuid();

        using var revised = await RecalculateAsync(
            fixture.Demo,
            fixture.Demo.Token,
            id,
            new
            {
                excluded = new[] { new { issueId = Guid.NewGuid(), reason = "anomaly", note = (string?)null } },
                weightHints = new[] { new { issueId = Guid.NewGuid(), hint = "more" } },
                userEstimateMinutes = 300,
            });

        revised.RootElement.GetProperty("revision").GetInt32().ShouldBe(2);
        revised.RootElement.GetProperty("p50Minutes").GetInt32().ShouldBe(created.RootElement.GetProperty("p50Minutes").GetInt32());
    }
}
