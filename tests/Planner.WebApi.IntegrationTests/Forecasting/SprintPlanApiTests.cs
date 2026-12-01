using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>Plan 16 end to end: the sprint plans over forecasts of the imported DEMO project, through the HTTP API and a real database.</summary>
[Collection(ForecastTestGroup.Name)]
[Trait("Plan", "16")]
[Trait("UC", "UC-11")]
public class SprintPlanApiTests
{
    private readonly ForecastFixture _fixture;

    public SprintPlanApiTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SyncWorld Demo => _fixture.Demo;

    // Every plan of a test has a name of its own: the tests share the project.
    private static string NewName() => $"Sprint {Guid.NewGuid():N}";

    private static object ForecastRequest(int? estimate = 300, string type = "story", string title = "Export download csv archive dump") => new
    {
        title,
        issueType = type,
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        userEstimateMinutes = estimate,
    };

    private async Task<JsonElement> SendAsync(
        HttpMethod method,
        string path,
        object? body = null,
        HttpStatusCode expected = HttpStatusCode.OK,
        string? token = null)
    {
        var response = await Demo.SendAsync(method, path, body, token);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(expected, text);
        if (text.Length == 0)
        {
            return default;
        }

        using var json = JsonDocument.Parse(text);
        return json.RootElement.Clone();
    }

    private async Task<JsonElement> ForecastAsync(object? request = null, string? token = null)
        => await SendAsync(HttpMethod.Post, "/forecasts", request ?? ForecastRequest(), HttpStatusCode.Created, token);

    private async Task<Guid> OkForecastAsync(int? estimate = 300, string? token = null, string title = "Export download csv archive dump")
    {
        var forecast = await ForecastAsync(ForecastRequest(estimate, title: title), token);
        forecast.GetProperty("status").GetString().ShouldBe("ok", forecast.GetRawText());
        return forecast.GetProperty("id").GetGuid();
    }

    private static object PlanBody(string? name, int? capacity, IEnumerable<Guid> ids, double? confidence = null, int? iterations = null)
        => new { name, capacityMinutes = capacity, confidence, iterations, forecastIds = ids };

    private async Task<JsonElement> CreatePlanAsync(IEnumerable<Guid> ids, int capacity = 2_000, string? name = null, string? token = null)
        => await SendAsync(HttpMethod.Post, "/sprint-plans", PlanBody(name ?? NewName(), capacity, ids), HttpStatusCode.Created, token);

    private static Guid[] Ids(JsonElement array, string property = "forecastId")
        => [.. array.EnumerateArray().Select(item => item.GetProperty(property).GetGuid())];

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static (int P15, int P50, int P85) Range(JsonElement element)
        => (element.GetProperty("p15Minutes").GetInt32(), element.GetProperty("p50Minutes").GetInt32(), element.GetProperty("p85Minutes").GetInt32());

    private Task<(int Plans, int Items, int Audit, int Predictions)> CountsAsync()
        => _fixture.QueryAsync(async db => (
            await db.SprintPlans.CountAsync(Ct),
            await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM planner.sprint_plan_item").SingleAsync(Ct),
            await db.AuditLog.CountAsync(Ct),
            await db.Predictions.CountAsync(Ct)));

    private Task<int> ForgetSampleAsync(Guid forecastId)
        => _fixture.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE planner.prediction SET sample_minutes = NULL WHERE id = {forecastId}", Ct));

    [DockerFact]
    public async Task APlan_IsCreatedReadListedChangedRecomputedAndDeleted()
    {
        var first = await OkForecastAsync(estimate: 300);
        var second = await OkForecastAsync(estimate: null, title: "Billing invoice payment receipt");
        var name = NewName();

        var response = await Demo.SendAsync(HttpMethod.Post, "/sprint-plans", PlanBody(name, 2_000, [first, second]));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var createdJson = await response.ReadJsonAsync();
        var created = createdJson.RootElement.Clone();
        var planId = created.GetProperty("id").GetGuid();
        response.Headers.Location!.ToString().ShouldEndWith($"/api/v1/projects/{Demo.ProjectId}/sprint-plans/{planId}");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue("a plan is personal");

        created.GetProperty("name").GetString().ShouldBe(name);
        created.GetProperty("confidence").GetDouble().ShouldBe(0.85);
        created.GetProperty("iterations").GetInt32().ShouldBe(10_000);
        created.GetProperty("isStale").GetBoolean().ShouldBeFalse();
        created.GetProperty("forecastIds").EnumerateArray().Select(id => id.GetGuid()).ShouldBe([first, second]);
        var result = created.GetProperty("result");
        Ids(result.GetProperty("items")).ShouldBe([first, second]);
        Ids(result.GetProperty("pFitPrefix")).ShouldBe([first, second]);
        result.GetProperty("excluded").GetArrayLength().ShouldBe(0);
        result.GetProperty("humanEstimateSumMinutes").GetInt32().ShouldBe(300);
        result.GetProperty("itemsWithHumanEstimate").GetInt32().ShouldBe(1);
        result.GetProperty("items")[0].GetProperty("confidence").GetString().ShouldBeOneOf("low", "medium", "high");
        result.GetProperty("items").EnumerateArray().Sum(item => item.GetProperty("varianceShare").GetDouble()).ShouldBe(1, 1e-9);
        result.GetProperty("distribution").GetArrayLength().ShouldBeInRange(2, 100);
        var (p15, p50, p85) = Range(result);
        p15.ShouldBeLessThanOrEqualTo(p50);
        p50.ShouldBeLessThanOrEqualTo(p85);

        var read = await SendAsync(HttpMethod.Get, $"/sprint-plans/{planId}");
        read.GetRawText().ShouldBe(created.GetRawText(), "creating and reading give the same plan");

        var list = await SendAsync(HttpMethod.Get, "/sprint-plans?pageSize=100");
        var listed = list.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == planId);
        listed.GetProperty("itemCount").GetInt32().ShouldBe(2);
        listed.GetProperty("p50Minutes").GetInt32().ShouldBe(p50);
        listed.GetProperty("isStale").GetBoolean().ShouldBeFalse();

        // The complete new state: another order and capacity.
        var updated = await SendAsync(HttpMethod.Put, $"/sprint-plans/{planId}", PlanBody(name, 60, [second, first], confidence: 0.5, iterations: 3_000));
        Ids(updated.GetProperty("result").GetProperty("items")).ShouldBe([second, first]);
        updated.GetProperty("capacityMinutes").GetInt32().ShouldBe(60);
        updated.GetProperty("iterations").GetInt32().ShouldBe(3_000);
        updated.GetProperty("createdAt").GetString().ShouldBe(created.GetProperty("createdAt").GetString());
        (await SendAsync(HttpMethod.Get, $"/sprint-plans/{planId}")).GetRawText().ShouldBe(updated.GetRawText());

        // The same tasks under another name, and a recalculation: the rows of the tasks are not touched.
        var renamed = await SendAsync(HttpMethod.Put, $"/sprint-plans/{planId}", PlanBody(NewName(), 60, [second, first], confidence: 0.5, iterations: 3_000));
        renamed.GetProperty("result").GetRawText().ShouldBe(updated.GetProperty("result").GetRawText());
        var recomputed = await SendAsync(HttpMethod.Post, $"/sprint-plans/{planId}/recompute");
        recomputed.GetProperty("result").GetRawText().ShouldBe(updated.GetProperty("result").GetRawText(), "the same tasks give the same numbers");
        recomputed.GetProperty("forecastIds").EnumerateArray().Select(id => id.GetGuid()).ShouldBe([second, first]);

        await SendAsync(HttpMethod.Delete, $"/sprint-plans/{planId}", expected: HttpStatusCode.NoContent);
        Code(await SendAsync(HttpMethod.Get, $"/sprint-plans/{planId}", expected: HttpStatusCode.NotFound)).ShouldBe("sprint_plan.not_found");
        (await _fixture.QueryAsync(db => db.SprintPlans.AnyAsync(p => p.Id == planId, Ct))).ShouldBeFalse();
        await SendAsync(HttpMethod.Get, $"/forecasts/{first}");
    }

    [DockerFact]
    public async Task APlanOfOneForecast_HasExactlyTheRangeOfTheForecast()
    {
        var checkedForecasts = 0;
        foreach (var title in new[] { "Export download csv archive dump", "Billing invoice payment receipt", "Login password session token" })
        {
            var forecast = await ForecastAsync(ForecastRequest(title: title));
            if (forecast.GetProperty("status").GetString() != "ok")
            {
                continue;
            }

            var plan = await CreatePlanAsync([forecast.GetProperty("id").GetGuid()]);

            Range(plan.GetProperty("result")).ShouldBe(Range(forecast), title);
            Range(plan.GetProperty("result").GetProperty("items")[0]).ShouldBe(Range(forecast), title);
            plan.GetProperty("result").GetProperty("items")[0].GetProperty("sampleSize").GetInt32().ShouldBe(forecast.GetProperty("analogCount").GetInt32());
            checkedForecasts++;
        }

        // A refusal has no range to compare with; a run of refusals only would check nothing.
        checkedForecasts.ShouldBeGreaterThan(0, "at least one of the forecasts must be ok");
    }

    [DockerFact]
    public async Task TwoForecastsOfOneCluster_AreNotDrawnTogether()
    {
        // Two equal inputs give two forecasts with one sample. Drawn together, every sum would be twice a time of the sample and the range would
        // be exactly twice that of one task; drawn independently, the sum is narrower than that.
        var first = await ForecastAsync();
        var second = await ForecastAsync();
        var ids = new[] { first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid() };

        var plan = await CreatePlanAsync(ids);

        var (p15, _, p85) = Range(first);
        var (sum15, _, sum85) = Range(plan.GetProperty("result"));
        (sum85 - sum15).ShouldBeLessThan(2 * (p85 - p15));
    }

    [DockerFact]
    public async Task Preview_AnswersAsTheSavedPlan_AndWritesNothing()
    {
        var first = await OkForecastAsync();
        var second = await OkForecastAsync(title: "Billing invoice payment receipt");
        var before = await CountsAsync();

        var response = await Demo.SendAsync(HttpMethod.Post, "/sprint-plans/preview", PlanBody("ignored", 900, [first, second]));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var previewJson = await response.ReadJsonAsync();
        var preview = previewJson.RootElement;

        (await CountsAsync()).ShouldBe(before, "a preview saves no plan, no item and no audit record");
        response.SqlCommands().ShouldBeLessThanOrEqualTo(4, "the membership and one query for all the forecasts");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        preview.GetProperty("confidence").GetDouble().ShouldBe(0.85);
        preview.GetProperty("capacityMinutes").GetInt32().ShouldBe(900);

        var saved = await CreatePlanAsync([first, second], capacity: 900);
        saved.GetProperty("result").GetRawText().ShouldBe(preview.GetProperty("result").GetRawText());
    }

    [DockerFact]
    public async Task APlanAndItsForecasts_BelongToTheirOwner_NotEvenToTheTeamLead()
    {
        var developer = _fixture.Developer.AccessToken;
        var theirs = await OkForecastAsync(token: developer);
        var mine = await OkForecastAsync();
        var plan = await CreatePlanAsync([theirs], token: developer);
        var path = $"/sprint-plans/{plan.GetProperty("id").GetGuid()}";

        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, path, null),
                     (HttpMethod.Put, path, PlanBody("x", 10, [mine])),
                     (HttpMethod.Post, $"{path}/recompute", null),
                     (HttpMethod.Delete, path, null),
                 })
        {
            Code(await SendAsync(method, url, body, HttpStatusCode.NotFound)).ShouldBe("sprint_plan.not_found", $"{method} by the team lead");
        }

        var listed = await SendAsync(HttpMethod.Get, "/sprint-plans?pageSize=100");
        Ids(listed.GetProperty("items"), "id").ShouldNotContain(plan.GetProperty("id").GetGuid());

        // A forecast of somebody else is no forecast at all, wherever it is named.
        Code(await SendAsync(HttpMethod.Post, "/sprint-plans", PlanBody(NewName(), 100, [mine, theirs]), HttpStatusCode.NotFound)).ShouldBe("forecast.not_found");
        Code(await SendAsync(HttpMethod.Post, "/sprint-plans/preview", PlanBody(null, 100, [theirs]), HttpStatusCode.NotFound)).ShouldBe("forecast.not_found");

        // Nor is a forecast of another project of the same user.
        var elsewhere = await _fixture.Small.SendAsync(HttpMethod.Post, "/sprint-plans/preview", PlanBody(null, 100, [mine]));
        elsewhere.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Somebody who is not a member does not learn that the project exists.
        Code(await SendAsync(HttpMethod.Get, path, expected: HttpStatusCode.NotFound, token: _fixture.Stranger.AccessToken)).ShouldBe("project.not_found");
        await SendAsync(HttpMethod.Get, path, expected: HttpStatusCode.OK, token: developer);

        var anonymous = await SyncWorld.SendAsync(Demo.Client, HttpMethod.Get, $"/api/v1/projects/{Demo.ProjectId}/sprint-plans", token: null);
        anonymous.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task ARefusalAndAForecastWithoutASample_AreExcluded_AndTheOldOneWorksAfterItIsCalculatedAgain()
    {
        var ok = await OkForecastAsync();
        var refused = (await ForecastAsync(ForecastRequest(type: "no such type"))).GetProperty("id").GetGuid();
        var old = await OkForecastAsync();
        await ForgetSampleAsync(old);

        var plan = await CreatePlanAsync([refused, ok, old]);
        var planId = plan.GetProperty("id").GetGuid();
        var excluded = plan.GetProperty("result").GetProperty("excluded");
        excluded.EnumerateArray().Select(item => (item.GetProperty("forecastId").GetGuid(), item.GetProperty("position").GetInt32(), item.GetProperty("reason").GetString()))
            .ShouldBe([(refused, 1, "refused"), (old, 3, "sampleUnavailable")]);
        excluded[0].GetProperty("abstainReason").GetString().ShouldBe("noHistory");
        excluded[1].GetProperty("abstainReason").ValueKind.ShouldBe(JsonValueKind.Null);
        Ids(plan.GetProperty("result").GetProperty("items")).ShouldBe([ok]);

        // Nothing to sum: a refusal of its own, with the same list.
        var problem = await SendAsync(HttpMethod.Post, "/sprint-plans/preview", PlanBody(null, 100, [refused, old]), HttpStatusCode.Conflict);
        Code(problem).ShouldBe("sprint_plan.no_forecastable_items");
        problem.GetProperty("excluded").EnumerateArray().Select(item => item.GetProperty("reason").GetString()).ShouldBe(["refused", "sampleUnavailable"]);

        // Calculating the forecast again saves its sample: the plan notices, and the task takes part.
        await SendAsync(HttpMethod.Post, $"/forecasts/{old}/recalculate", new { userEstimateMinutes = 300 });
        (await SendAsync(HttpMethod.Get, $"/sprint-plans/{planId}")).GetProperty("isStale").GetBoolean().ShouldBeTrue();

        var recomputed = await SendAsync(HttpMethod.Post, $"/sprint-plans/{planId}/recompute");

        recomputed.GetProperty("isStale").GetBoolean().ShouldBeFalse();
        Ids(recomputed.GetProperty("result").GetProperty("items")).ShouldBe([ok, old]);
        Ids(recomputed.GetProperty("result").GetProperty("excluded")).ShouldBe([refused]);
    }

    [DockerFact]
    public async Task ARefusedRecomputationOrChange_LeavesTheStoredPlanAsItIs()
    {
        var first = await OkForecastAsync();
        var second = await OkForecastAsync(title: "Billing invoice payment receipt");
        var name = NewName();
        var planId = (await CreatePlanAsync([first, second], name: name)).GetProperty("id").GetGuid();
        var path = $"/sprint-plans/{planId}";

        // Nothing of the plan can take part any more: one task lost its sample, the other became a refusal.
        await ForgetSampleAsync(first);
        await _fixture.QueryAsync(db => db.Database.ExecuteSqlAsync(
            $"""
            UPDATE planner.prediction SET status = 'abstained', abstain_reason = 'too_few_issues', p15_minutes = NULL, p50_minutes = NULL,
                   p85_minutes = NULL, sample_minutes = NULL WHERE id = {second}
            """,
            Ct));
        var stored = await SendAsync(HttpMethod.Get, path);
        stored.GetProperty("isStale").GetBoolean().ShouldBeTrue();
        var before = await CountsAsync();

        var recomputed = await SendAsync(HttpMethod.Post, $"{path}/recompute", expected: HttpStatusCode.Conflict);
        var changed = await SendAsync(HttpMethod.Put, path, PlanBody(NewName(), 60, [second, first], confidence: 0.5), HttpStatusCode.Conflict);

        Code(recomputed).ShouldBe("sprint_plan.no_forecastable_items");
        recomputed.GetProperty("excluded").EnumerateArray().Select(item => item.GetProperty("reason").GetString()).ShouldBe(["sampleUnavailable", "refused"]);
        Code(changed).ShouldBe("sprint_plan.no_forecastable_items");
        Ids(changed.GetProperty("excluded")).ShouldBe([second, first]);

        // The codes of the capacity and of the number of tasks, of a change too.
        foreach (var (body, code) in new (object, string)[]
                 {
                     (PlanBody(NewName(), 0, [first]), "sprint_plan.invalid_capacity"),
                     (PlanBody(NewName(), null, [first]), "sprint_plan.invalid_capacity"),
                     (PlanBody(NewName(), 100, Enumerable.Range(0, 51).Select(_ => Guid.NewGuid())), "sprint_plan.too_many_items"),
                 })
        {
            Code(await SendAsync(HttpMethod.Put, path, body, HttpStatusCode.BadRequest)).ShouldBe(code);
        }

        (await SendAsync(HttpMethod.Get, path)).GetRawText().ShouldBe(stored.GetRawText(), "name, tasks, result and times are those stored before");
        (await CountsAsync()).ShouldBe(before, "no item and no audit record is written");
    }

    [DockerFact]
    public async Task APlanIsStale_AfterAnExclusionOfAnAnalog_AndAfterAChangeOfTheEstimate()
    {
        var forecast = await ForecastAsync();
        var id = forecast.GetProperty("id").GetGuid();
        var planId = (await CreatePlanAsync([id])).GetProperty("id").GetGuid();

        async Task<bool> StaleAsync()
        {
            var plan = await SendAsync(HttpMethod.Get, $"/sprint-plans/{planId}");
            var list = await SendAsync(HttpMethod.Get, "/sprint-plans?pageSize=100");
            var listed = list.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == planId);
            listed.GetProperty("isStale").GetBoolean().ShouldBe(plan.GetProperty("isStale").GetBoolean(), "the list and the plan agree");
            return plan.GetProperty("isStale").GetBoolean();
        }

        await SendAsync(HttpMethod.Post, $"/forecasts/{id}/recalculate", new { userEstimateMinutes = 300 });
        (await StaleAsync()).ShouldBeFalse("the same sample and estimate");

        await SendAsync(HttpMethod.Post, $"/forecasts/{id}/recalculate", new { userEstimateMinutes = 100 });
        (await StaleAsync()).ShouldBeTrue("the estimate changed");
        (await SendAsync(HttpMethod.Post, $"/sprint-plans/{planId}/recompute")).GetProperty("result").GetProperty("humanEstimateSumMinutes").GetInt32().ShouldBe(100);
        (await StaleAsync()).ShouldBeFalse();

        var analog = forecast.GetProperty("analogs")[0].GetProperty("issueId").GetGuid();
        var recalculated = await SendAsync(
            HttpMethod.Post, $"/forecasts/{id}/recalculate", new { userEstimateMinutes = 100, excluded = new[] { new { issueId = analog } } });
        (await StaleAsync()).ShouldBeTrue("an analog was excluded");

        var after = await SendAsync(HttpMethod.Post, $"/sprint-plans/{planId}/recompute");
        Range(after.GetProperty("result")).ShouldBe(Range(recalculated));
    }

    [DockerFact]
    public async Task TheRefusalsOfARequest_HaveTheirCodes_AndSaveNothing()
    {
        var id = await OkForecastAsync();
        var name = NewName();
        await CreatePlanAsync([id], name: name);
        var before = await CountsAsync();

        async Task ProblemAsync(object body, HttpStatusCode status, string code, string? field = null, string? fieldCode = null)
        {
            var problem = await SendAsync(HttpMethod.Post, "/sprint-plans", body, status);
            Code(problem).ShouldBe(code);
            if (field is not null)
            {
                problem.GetProperty("errors").GetProperty(field).EnumerateArray().Select(item => item.GetString()).ShouldContain(fieldCode);
            }
        }

        await ProblemAsync(PlanBody(name, 100, [id]), HttpStatusCode.Conflict, "sprint_plan.name_taken");
        await ProblemAsync(PlanBody(NewName(), 0, [id]), HttpStatusCode.BadRequest, "sprint_plan.invalid_capacity", "capacityMinutes", "out_of_range");
        await ProblemAsync(PlanBody(NewName(), null, [id]), HttpStatusCode.BadRequest, "sprint_plan.invalid_capacity", "capacityMinutes", "required");
        await ProblemAsync(
            PlanBody(NewName(), 100, Enumerable.Range(0, 51).Select(_ => Guid.NewGuid())),
            HttpStatusCode.BadRequest, "sprint_plan.too_many_items", "forecastIds", "too_many");
        await ProblemAsync(PlanBody(null, 100, [id]), HttpStatusCode.BadRequest, "validation.failed", "name", "required");
        await ProblemAsync(PlanBody(NewName(), 100, []), HttpStatusCode.BadRequest, "validation.failed", "forecastIds", "required");
        await ProblemAsync(PlanBody(NewName(), 100, [id, id]), HttpStatusCode.BadRequest, "validation.failed", "forecastIds", "duplicate");
        await ProblemAsync(PlanBody(NewName(), 100, [id], confidence: 0.9), HttpStatusCode.BadRequest, "validation.failed", "confidence", "invalid");
        await ProblemAsync(PlanBody(NewName(), 100, [id], iterations: 100), HttpStatusCode.BadRequest, "validation.failed", "iterations", "out_of_range");
        await ProblemAsync(PlanBody(NewName(), 100, [Guid.NewGuid()]), HttpStatusCode.NotFound, "forecast.not_found");

        (await CountsAsync()).ShouldBe(before);
    }

    [DockerFact]
    public async Task ANullElementOfForecastIds_IsAValidationErrorOfThatField_InEveryRequestThatTakesThem()
    {
        var id = await OkForecastAsync();
        var planId = (await CreatePlanAsync([id], name: NewName())).GetProperty("id").GetGuid();
        var before = await CountsAsync();
        var body = System.Text.Json.Nodes.JsonNode.Parse($$"""{ "name": "{{NewName()}}", "capacityMinutes": 100, "forecastIds": ["{{id}}", null] }""")!;

        foreach (var (method, url) in new[]
                 {
                     (HttpMethod.Post, "/sprint-plans"),
                     (HttpMethod.Post, "/sprint-plans/preview"),
                     (HttpMethod.Put, $"/sprint-plans/{planId}"),
                 })
        {
            var problem = await SendAsync(method, url, body, HttpStatusCode.BadRequest);

            Code(problem).ShouldBe("validation.failed");
            problem.GetProperty("errors").TryGetProperty("forecastIds[1]", out var codes).ShouldBeTrue(problem.GetRawText());
            codes.EnumerateArray().Select(item => item.GetString()).ShouldBe(["invalid_format"]);
        }

        (await CountsAsync()).ShouldBe(before);
    }

    [DockerFact]
    public async Task TheAuditLog_KeepsTheActionsPrivate()
    {
        var id = await OkForecastAsync();
        var name = $"Private plan {Guid.NewGuid():N}";
        var planId = (await CreatePlanAsync([id], name: name)).GetProperty("id").GetGuid();
        await SendAsync(HttpMethod.Post, $"/sprint-plans/{planId}/recompute");
        await SendAsync(HttpMethod.Delete, $"/sprint-plans/{planId}", expected: HttpStatusCode.NoContent);

        var rows = await _fixture.QueryAsync(db => db.AuditLog.AsNoTracking()
            .Where(entry => entry.TargetId == planId.ToString())
            .OrderBy(entry => entry.Id)
            .ToListAsync(Ct));
        rows.Select(row => row.Action).ShouldBe(["sprint_plan.created", "sprint_plan.updated", "sprint_plan.deleted"]);
        rows.ShouldAllBe(row => row.TargetType == "sprint_plan" && row.ProjectId == Demo.ProjectId);
        rows.ShouldAllBe(row => !JsonSerializer.Serialize(row.Details, JsonSerializerOptions.Default).Contains(name, StringComparison.Ordinal));

        // The journal of the project, which only a team lead reads, does not show them.
        var journal = await SendAsync(HttpMethod.Get, "/audit?pageSize=100");
        journal.GetRawText().ShouldNotContain("sprint_plan");
    }

    [DockerFact]
    public async Task DeletingAProject_RemovesItsPlans()
    {
        var world = await SyncWorld.SetUpAsync(_fixture.Factory, "SMALL");
        await world.StartSyncAcceptedAsync("full");
        var forecast = await world.SendAsync(HttpMethod.Post, "/forecasts", ForecastRequest());
        forecast.StatusCode.ShouldBe(HttpStatusCode.Created);
        using var json = await forecast.ReadJsonAsync();
        var id = json.RootElement.GetProperty("id").GetGuid();

        // SMALL has little history: the forecast may be a refusal, so the sample is put there for the plan.
        await _fixture.QueryAsync(db => db.Database.ExecuteSqlAsync(
            $"""
            UPDATE planner.prediction SET status = 'ok', abstain_reason = NULL, p15_minutes = 60, p50_minutes = 60, p85_minutes = 60,
                   analog_count = 1, sample_minutes = ARRAY[60] WHERE id = {id}
            """,
            Ct));
        var created = await world.SendAsync(HttpMethod.Post, "/sprint-plans", PlanBody("Small", 100, [id]));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        (await _fixture.QueryAsync(db => db.SprintPlans.CountAsync(p => p.ProjectId == world.ProjectId, Ct))).ShouldBe(1);

        var deleted = await SyncWorld.SendAsync(world.Client, HttpMethod.Delete, $"/api/v1/projects/{world.ProjectId}", world.Token, new { confirmKey = "SMALL" });
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Ct));

        (await _fixture.QueryAsync(db => db.SprintPlans.CountAsync(p => p.ProjectId == world.ProjectId, Ct))).ShouldBe(0);
    }
}
