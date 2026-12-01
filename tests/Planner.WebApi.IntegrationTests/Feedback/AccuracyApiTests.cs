using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

internal sealed class RatioRow
{
    public int Active { get; set; }

    public int Estimate { get; set; }
}

/// <summary>
/// Plan 10, test 9: the personal profile of accuracy. Every number is checked against a count made here, from rows read with SQL
/// of the test, not against the code that makes them; and the profile is never anybody else's.
/// </summary>
[Collection(FeedbackTestGroup.Name)]
[Trait("UC", "UC-05")]
public class AccuracyApiTests
{
    private readonly FeedbackFixture _fixture;

    public AccuracyApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string AccuracyUrl(FeedbackWorld w) => $"/api/v1/me/accuracy?projectId={w.ProjectId}";

    /// <summary>The usable issues the account is the primary person of that have an estimate: what the profile of its owner is made of.</summary>
    private Task<List<RatioRow>> RowsOfAsync(FeedbackWorld w, string account)
        => _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<RatioRow>(
                $"""
                SELECT i.time_spent_minutes AS active, i.original_estimate_minutes AS estimate
                FROM planner.issue i
                JOIN planner.tracker_person p ON p.id = i.primary_person_id
                WHERE i.project_id = {w.ProjectId} AND p.external_account_id = {account}
                  AND i.is_eligible AND NOT i.deleted_in_tracker AND i.original_estimate_minutes > 0 AND i.target_source = 'worklog'
                ORDER BY i.external_key
                """)
            .ToListAsync(Ct));

    private static void ShouldMatchEstimates(JsonElement estimates, List<RatioRow> rows)
    {
        estimates.GetProperty("status").GetString().ShouldBe("ok");
        estimates.GetProperty("issueCount").GetInt32().ShouldBe(rows.Count);
        estimates.GetProperty("medianActualToEstimate").GetDouble().ShouldBe(FeedbackJson.Median(rows.Select(row => (double)row.Active / row.Estimate)), 1e-9);
        estimates.GetProperty("withinFactorShare").GetDouble().ShouldBe((double)rows.Count(row => FeedbackJson.WithinFactor(row.Active, row.Estimate)) / rows.Count, 1e-12);
    }

    [DockerFact]
    public async Task Profile_OfALinkedDeveloper_MatchesTheIndependentCount_ForEstimatesAndForecasts()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        await w.LinkAccountAsync(dev, "acc-1");
        var rows = await RowsOfAsync(w, "acc-1");
        rows.Count.ShouldBeGreaterThanOrEqualTo(5, "the demo account has enough estimated issues");

        // The profile is made of issues with a logged time only: the account also has usable issues with an estimate alone, and none of them is in it.
        var estimateOnly = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM planner.issue i
                JOIN planner.tracker_person p ON p.id = i.primary_person_id
                WHERE i.project_id = {w.ProjectId} AND p.external_account_id = 'acc-1' AND i.is_eligible AND NOT i.deleted_in_tracker
                  AND i.original_estimate_minutes > 0 AND i.target_source = 'estimate'
                """).SingleAsync(Ct));
        estimateOnly.ShouldBeGreaterThan(0, "the scenario needs estimate-only issues of the account, which must not be counted");

        // Six forecasts of the developer, linked to completed issues of very different lengths (so that some fall outside the range).
        var issues = await w.EligibleIssuesAsync();
        var picks = new[] { 0, issues.Count / 5, 2 * issues.Count / 5, 3 * issues.Count / 5, 4 * issues.Count / 5, issues.Count - 1 }.Select(i => issues[i]).ToList();
        var forecasts = new List<(int P15, int P50, int P85, int Actual)>();
        foreach (var pick in picks)
        {
            var id = await w.CreateForecastIdAsync(dev);
            using var linked = await w.LinkOkAsync(dev, id, pick.Key);
            var root = linked.RootElement;
            root.GetProperty("actual").GetProperty("effortMinutes").GetInt32().ShouldBe(pick.TargetMinutes!.Value);
            forecasts.Add((root.GetProperty("p15Minutes").GetInt32(), root.GetProperty("p50Minutes").GetInt32(), root.GetProperty("p85Minutes").GetInt32(), pick.TargetMinutes.Value));
        }

        forecasts.Count(f => f.P15 <= f.Actual && f.Actual <= f.P85).ShouldBeInRange(1, 5, "the picks must tell a range that holds from one that does not");

        using var profile = await (await w.SendAsync(dev, HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK);
        var root2 = profile.RootElement;
        root2.GetProperty("projectId").GetGuid().ShouldBe(w.ProjectId);
        root2.GetProperty("minSamples").GetInt32().ShouldBe(5);
        root2.GetProperty("factor").GetDouble().ShouldBe(1.5);

        ShouldMatchEstimates(root2.GetProperty("estimates"), rows);

        var own = root2.GetProperty("forecasts");
        own.GetProperty("status").GetString().ShouldBe("ok");
        own.GetProperty("count").GetInt32().ShouldBe(6);
        own.GetProperty("withinRangeShare").GetDouble().ShouldBe((double)forecasts.Count(f => f.P15 <= f.Actual && f.Actual <= f.P85) / 6, 1e-12);
        own.GetProperty("medianActualToP50").GetDouble().ShouldBe(FeedbackJson.Median(forecasts.Select(f => (double)f.Actual / f.P50)), 1e-9);
        own.GetProperty("nominalCoverage").GetDouble().ShouldBe(0.7);
    }

    [DockerFact]
    public async Task Profile_OfATeamLead_IsTheirOwn_NeverTheDevelopers_AndNothingInTheRequestChangesWhoseItIs()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        await w.LinkAccountAsync(dev, "acc-1");
        var devRows = await RowsOfAsync(w, "acc-1");
        var id = await w.CreateForecastIdAsync(dev);
        using (await w.LinkOkAsync(dev, id, FeedbackWorld.PlainCompletedKeys()[0]))
        {
        }

        // The team lead has nothing linked and made no forecast: the profile says so, and has none of the developer's numbers.
        using (var empty = await (await w.SendAsync(w.Lead, HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK))
        {
            var estimates = empty.RootElement.GetProperty("estimates");
            estimates.GetProperty("status").GetString().ShouldBe("notLinked");
            estimates.IsNullOrMissing("issueCount").ShouldBeTrue();
            estimates.IsNullOrMissing("medianActualToEstimate").ShouldBeTrue();
            estimates.IsNullOrMissing("withinFactorShare").ShouldBeTrue();
            var forecasts = empty.RootElement.GetProperty("forecasts");
            forecasts.GetProperty("status").GetString().ShouldBe("insufficientData");
            forecasts.IsNullOrMissing("count").ShouldBeTrue();
            forecasts.IsNullOrMissing("withinRangeShare").ShouldBeTrue();
        }

        // Once linked to another account the team lead gets the numbers of that account, which are not the developer's.
        await w.LinkAccountAsync(w.Lead, "acc-2");
        var leadRows = await RowsOfAsync(w, "acc-2");
        var leadBody = await (await w.SendAsync(w.Lead, HttpMethod.Get, AccuracyUrl(w))).BodyAsync();
        using (var json = JsonDocument.Parse(leadBody))
        {
            ShouldMatchEstimates(json.RootElement.GetProperty("estimates"), leadRows);
        }

        (leadRows.Count, FeedbackJson.Median(leadRows.Select(row => (double)row.Active / row.Estimate)))
            .ShouldNotBe((devRows.Count, FeedbackJson.Median(devRows.Select(row => (double)row.Active / row.Estimate))), "two accounts, two profiles");

        // There is no way to ask for somebody else's: whatever is added to the request is ignored.
        var devBody = await (await w.SendAsync(w.Lead, HttpMethod.Get, $"{AccuracyUrl(w)}&userId={dev.UserId}&personId={dev.UserId}&accountId=acc-1&externalAccountId=acc-1&email={dev.Email}")).BodyAsync();
        devBody.ShouldBe(leadBody);
    }

    [DockerFact]
    public async Task Profile_NeedsAMemberAndAProject()
    {
        var w = await _fixture.NewWorldAsync();
        var stranger = await w.World.Client.RegisterAsync();

        await (await w.SendAsync(stranger, HttpMethod.Get, AccuracyUrl(w))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, "/api/v1/me/accuracy")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "projectId", "required");
        (await w.SendAsync(null, HttpMethod.Get, AccuracyUrl(w))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task Profile_OfAMemberWithoutData_HasNoNumbers()
    {
        var w = await _fixture.NewWorldAsync();

        using var profile = await (await w.SendAsync(w.Developers[0], HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK);

        profile.RootElement.GetProperty("estimates").GetProperty("status").GetString().ShouldBe("notLinked");
        profile.RootElement.GetProperty("forecasts").GetProperty("status").GetString().ShouldBe("insufficientData");
        profile.RootElement.GetProperty("forecasts").GetProperty("nominalCoverage").GetDouble().ShouldBe(0.7);
    }

    [DockerFact]
    public async Task Profile_FourForecastsAreNotEnough_FiveAre()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        var keys = FeedbackWorld.PlainCompletedKeys();

        for (var i = 0; i < 5; i++)
        {
            var id = await w.CreateForecastIdAsync(dev);
            using (await w.LinkOkAsync(dev, id, keys[i]))
            {
            }

            using var profile = await (await w.SendAsync(dev, HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK);
            var forecasts = profile.RootElement.GetProperty("forecasts");
            forecasts.GetProperty("status").GetString().ShouldBe(i < 4 ? "insufficientData" : "ok");
            forecasts.IsNullOrMissing("count").ShouldBe(i < 4);
        }
    }

    [DockerFact]
    public async Task Profile_EdgesOfTheFactor_AreInside_JustBeyondThemIsNot_AndFourEstimatesAreTooFew()
    {
        var w = await _fixture.NewWorldAsync();
        var dev = w.Developers[0];
        await w.LinkAccountAsync(dev, "acc-3");

        // Six issues of the account with exactly the numbers of the edge cases; its other issues lose their estimate and drop out.
        var crafted = new (int Active, int Estimate)[] { (450, 300), (200, 300), (449, 300), (451, 300), (199, 300), (300, 300) };
        var ids = await _fixture.Factory.QueryAsync(async db => await db.Database.SqlQuery<Guid>(
                $"""
                SELECT i.id AS "Value" FROM planner.issue i
                JOIN planner.tracker_person p ON p.id = i.primary_person_id
                WHERE i.project_id = {w.ProjectId} AND p.external_account_id = 'acc-3' AND i.is_eligible AND NOT i.deleted_in_tracker
                ORDER BY i.external_key
                """).ToListAsync(Ct));
        ids.Count.ShouldBeGreaterThanOrEqualTo(crafted.Length);

        await _fixture.Factory.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"UPDATE planner.issue SET original_estimate_minutes = NULL WHERE id = ANY({ids.ToArray()})", Ct);
            for (var i = 0; i < crafted.Length; i++)
            {
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE planner.issue SET time_spent_minutes = {crafted[i].Active}, target_minutes = {crafted[i].Active}, target_source = 'worklog', original_estimate_minutes = {crafted[i].Estimate} WHERE id = {ids[i]}",
                    Ct);
            }

            return 0;
        });

        var rows = crafted.Select(c => new RatioRow { Active = c.Active, Estimate = c.Estimate }).ToList();
        using (var six = await (await w.SendAsync(dev, HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK))
        {
            var estimates = six.RootElement.GetProperty("estimates");
            ShouldMatchEstimates(estimates, rows);
            estimates.GetProperty("withinFactorShare").GetDouble().ShouldBe(4.0 / 6, 1e-12, "1.5, 2/3, 1 and 449/300 are inside; 451/300 and 199/300 are not");
        }

        // Five are enough, four are not.
        await _fixture.Factory.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"UPDATE planner.issue SET original_estimate_minutes = NULL WHERE id = {ids[5]}", Ct);
            return 0;
        });
        using (var five = await (await w.SendAsync(dev, HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK))
        {
            ShouldMatchEstimates(five.RootElement.GetProperty("estimates"), rows.Take(5).ToList());
        }

        await _fixture.Factory.QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"UPDATE planner.issue SET original_estimate_minutes = NULL WHERE id = {ids[4]}", Ct);
            return 0;
        });
        using var four = await (await w.SendAsync(dev, HttpMethod.Get, AccuracyUrl(w))).ExpectAsync(HttpStatusCode.OK);
        var insufficient = four.RootElement.GetProperty("estimates");
        insufficient.GetProperty("status").GetString().ShouldBe("insufficientData");
        insufficient.IsNullOrMissing("issueCount").ShouldBeTrue();
        insufficient.IsNullOrMissing("medianActualToEstimate").ShouldBeTrue();
        insufficient.IsNullOrMissing("withinFactorShare").ShouldBeTrue();
    }
}
