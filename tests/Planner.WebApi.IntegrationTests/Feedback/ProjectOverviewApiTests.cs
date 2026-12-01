using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Issues;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

/// <summary>Plan 18, block 4, over PostgreSQL and HTTP: the first page of a project, what is in it and whose.</summary>
[Collection(FeedbackTestGroup.Name)]
public class ProjectOverviewApiTests
{
    private readonly FeedbackFixture _fixture;

    public ProjectOverviewApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(Guid projectId) => $"/api/v1/projects/{projectId}/overview";

    private static async Task<(JsonElement Root, string Body)> OverviewAsync(FeedbackWorld w, Registered user, Guid? projectId = null)
    {
        var response = await w.SendAsync(user, HttpMethod.Get, Url(projectId ?? w.ProjectId));
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        using var json = JsonDocument.Parse(body);
        return (json.RootElement.Clone(), body);
    }

    private static int Count(JsonElement parent, string name) => parent.GetProperty(name).GetInt32();

    [DockerFact]
    public async Task EachMember_SeesTheProjectAndOnlyTheirOwnForecastsAndPlans()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        var issues = await w.EligibleIssuesAsync();
        var open = FeedbackWorld.OpenKeys()[0];

        // The developer: six forecasts; two with a fact, one waiting, one refusal. The team lead: one with a fact.
        var made = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            made.Add(await w.CreateForecastIdAsync(developer));
        }

        var within = 0;
        for (var i = 0; i < 2; i++)
        {
            using var linked = await w.LinkOkAsync(developer, made[i], issues[i * (issues.Count - 1)].Key);
            if (linked.RootElement.GetProperty("actual").GetProperty("withinRange").GetBoolean())
            {
                within++;
            }
        }

        using (await w.LinkOkAsync(developer, made[2], open))
        {
        }

        using (var refused = await w.CreateForecastAsync(developer, new { title = "Export download of an unknown type", issueType = "epic" }))
        {
            made.Add(refused.RootElement.GetProperty("id").GetGuid());
        }

        var leads = await w.CreateForecastIdAsync(w.Lead, FeedbackWorld.ExportRequest(title: "Export download csv of the team lead"));
        using (await w.LinkOkAsync(w.Lead, leads, issues[1].Key))
        {
        }

        var plan = await (await w.SendAsync(
                developer,
                HttpMethod.Post,
                $"/api/v1/projects/{w.ProjectId}/sprint-plans",
                new { name = "Sprint of the developer", capacityMinutes = 2000, forecastIds = new[] { made[3], made[4] } }))
            .ExpectAsync(HttpStatusCode.Created);
        var planId = plan.RootElement.GetProperty("id").GetGuid();

        var (own, ownBody) = await OverviewAsync(w, developer);

        var forecasts = own.GetProperty("forecasts");
        Count(forecasts, "total").ShouldBe(6);
        Count(forecasts, "withFact").ShouldBe(2);
        Count(forecasts, "withinRange").ShouldBe(within);
        Count(forecasts, "waitingForFact").ShouldBe(1);
        forecasts.GetProperty("recent").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .ShouldBe(Enumerable.Reverse(made).Take(5));

        var plans = own.GetProperty("sprintPlans");
        Count(plans, "count").ShouldBe(1);
        plans.GetProperty("latest").GetProperty("id").GetGuid().ShouldBe(planId);
        plans.GetProperty("latest").GetProperty("taskCount").GetInt32().ShouldBe(2);

        own.GetProperty("coverage").ValueKind.ShouldBe(JsonValueKind.Null);
        ownBody.ShouldNotContain(leads.ToString());
        ownBody.ShouldNotContain("of the team lead");
        ownBody.ShouldNotContain(w.Lead.UserId.ToString());
        ownBody.ShouldNotContain(w.Lead.Email);

        var (lead, leadBody) = await OverviewAsync(w, w.Lead);

        Count(lead.GetProperty("forecasts"), "total").ShouldBe(1);
        Count(lead.GetProperty("forecasts"), "waitingForFact").ShouldBe(0);
        Count(lead.GetProperty("sprintPlans"), "count").ShouldBe(0);
        lead.GetProperty("sprintPlans").GetProperty("latest").ValueKind.ShouldBe(JsonValueKind.Null);
        leadBody.ShouldNotContain(planId.ToString());
        leadBody.ShouldNotContain("Sprint of the developer");
        foreach (var id in made)
        {
            leadBody.ShouldNotContain(id.ToString());
        }

        // The project's part is the same for both: the data and the synchronization.
        lead.GetProperty("data").GetRawText().ShouldBe(own.GetProperty("data").GetRawText());
        lead.GetProperty("sync").GetRawText().ShouldBe(own.GetProperty("sync").GetRawText());
        own.GetProperty("sync").GetProperty("lastSuccessAt").ValueKind.ShouldBe(JsonValueKind.String);

        // The coverage of the lead, against the types the database holds.
        var types = await _fixture.Factory.QueryAsync(db => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == w.ProjectId && i.IsEligible && !i.DeletedInTracker && i.Features != null)
            .GroupBy(i => i.Features!.IssueType)
            .Select(group => new { Type = group.Key, Count = group.Count() })
            .ToListAsync(Ct));
        var coverage = lead.GetProperty("coverage");
        Count(coverage, "typeCount").ShouldBe(types.Count);
        Count(coverage, "forecastableTypeCount").ShouldBe(types.Count(type => type.Count >= 5));
        coverage.GetProperty("types").EnumerateArray()
            .Select(type => $"{type.GetProperty("type").GetString()}:{type.GetProperty("eligibleCount").GetInt32()}")
            .Order(StringComparer.Ordinal)
            .ShouldBe(types.Select(type => $"{type.Type}:{type.Count}").Order(StringComparer.Ordinal));
        lead.GetProperty("data").GetProperty("sufficient").GetBoolean().ShouldBeTrue();
        lead.GetProperty("data").GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(types.Sum(type => type.Count));
    }

    [DockerFact]
    public async Task AProjectThatWasNeverImported_HasAnEmptyOverview_AndOnlyItsMembersSeeIt()
    {
        var w = await _fixture.NewWorldAsync();
        var fresh = await SyncWorld.SetUpAsync(w.Factory, "SMALL");

        var (page, _) = await OverviewAsync(w, fresh.User, fresh.ProjectId);

        page.GetProperty("data").GetProperty("sufficient").GetBoolean().ShouldBeFalse();
        page.GetProperty("data").GetProperty("readiness").GetProperty("level").GetString().ShouldBe("red");
        var sync = page.GetProperty("sync");
        sync.GetProperty("autoSyncMode").GetString().ShouldBe("off");
        sync.GetProperty("lastSuccessAt").ValueKind.ShouldBe(JsonValueKind.Null);
        sync.GetProperty("nextRunAt").ValueKind.ShouldBe(JsonValueKind.Null);
        Count(page.GetProperty("forecasts"), "total").ShouldBe(0);
        page.GetProperty("forecasts").GetProperty("recent").GetArrayLength().ShouldBe(0);
        Count(page.GetProperty("sprintPlans"), "count").ShouldBe(0);
        Count(page.GetProperty("coverage"), "typeCount").ShouldBe(0);

        // Not a member of that project (the lead of another one is nobody there); nobody at all.
        await (await w.SendAsync(w.Lead, HttpMethod.Get, Url(fresh.ProjectId))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(fresh.User, HttpMethod.Get, Url(w.ProjectId))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        (await w.SendAsync(null, HttpMethod.Get, Url(w.ProjectId))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
