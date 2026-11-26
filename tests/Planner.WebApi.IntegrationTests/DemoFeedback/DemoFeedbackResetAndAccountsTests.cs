using System.Net;
using Microsoft.EntityFrameworkCore;
using Planner.Application.Features.Analytics;
using Planner.Infrastructure.Persistence.Seed;
using Planner.WebApi.IntegrationTests.Feedback;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.DemoFeedback;

/// <summary>Plan 12, tests 7 (reset), 8 and 12: starting over, leaving what is not the seed's alone, and the tracker accounts.</summary>
[Collection(DemoFeedbackTestGroup.Name)]
public class DemoFeedbackResetAndAccountsTests
{
    private readonly DemoFeedbackFixture _fixture;

    public DemoFeedbackResetAndAccountsTests(DemoFeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset EndOfData = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<string, string?> FeedbackOn = new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true" };

    private static readonly IReadOnlyDictionary<string, string?> FeedbackReset = new Dictionary<string, string?>
    {
        ["Seed:DemoFeedback"] = "true",
        ["Seed:DemoFeedbackReset"] = "true",
    };

    private static readonly IReadOnlyDictionary<string, string?> FeedbackWithAccounts = new Dictionary<string, string?>
    {
        ["Seed:DemoFeedback"] = "true",
        ["Seed:DemoFeedbackLinkAccounts"] = "true",
    };

    private static readonly IReadOnlyDictionary<string, string?> FeedbackResetWithAccounts = new Dictionary<string, string?>
    {
        ["Seed:DemoFeedback"] = "true",
        ["Seed:DemoFeedbackReset"] = "true",
        ["Seed:DemoFeedbackLinkAccounts"] = "true",
    };

    private static readonly object ExportRequest = new
    {
        title = "Export download csv archive dump",
        issueType = "story",
        components = new[] { "export" },
        labels = new[] { "export", "files" },
        userEstimateMinutes = 300,
    };

    // ---- 7 and 8: the reset

    [DockerFact]
    public async Task Reset_MakesTheSameNumbersAgainUnderNewIds_AndNeverTouchesAForecastMadeThroughTheApi()
    {
        var first = _fixture.Start(FeedbackOn);
        Guid demoId;
        Guid smallId;
        List<PredictionRow> before;
        Guid realOnDemo;
        Guid realOnSmall;
        (int Predictions, int Analogs, int Audit, int Users, int Members) countsBefore;
        string database;
        try
        {
            var lead = await DemoSession.SignInAsync(first);
            (demoId, smallId) = (lead.DemoId, lead.SmallId);

            // Two forecasts made today, through the API, the way a person would: one in DEMO and one in SMALL.
            realOnDemo = await CreateRealForecastAsync(lead, demoId);
            realOnSmall = await CreateRealForecastAsync(lead, smallId);

            before = await first.PredictionsAsync(demoId);
            countsBefore = await first.CountsAsync();
        }
        finally
        {
            database = await DemoFeedbackFixture.StopAsync(first);
        }

        await using var second = _fixture.Start(FeedbackReset, database);
        _ = second.CreateClient();
        var after = await second.PredictionsAsync(demoId);

        // The seed's forecasts: the same number of them, the same numbers per author and issue, other ids.
        var seededBefore = before.Where(row => row.CreatedAt < EndOfData).ToList();
        var seededAfter = after.Where(row => row.CreatedAt < EndOfData).ToList();
        seededAfter.Count.ShouldBe(seededBefore.Count);
        seededAfter.Count(row => row.Status == "ok").ShouldBe(44);
        seededAfter.Select(row => row.Id).Intersect(seededBefore.Select(row => row.Id)).ShouldBeEmpty("a reset makes new forecasts");
        Numbers(seededAfter).ShouldBe(Numbers(seededBefore));

        // What the API made is still there, with its id, in both projects.
        after.ShouldContain(row => row.Id == realOnDemo);
        (await second.PredictionsAsync(smallId)).ShouldContain(row => row.Id == realOnSmall);
        after.Count(row => row.CreatedAt >= EndOfData).ShouldBe(before.Count(row => row.CreatedAt >= EndOfData));

        // Users, members, the audit log: the authors stay; a reset only writes new entries for the new forecasts.
        var countsAfter = await second.CountsAsync();
        countsAfter.Users.ShouldBe(countsBefore.Users);
        countsAfter.Members.ShouldBe(countsBefore.Members);
        countsAfter.Predictions.ShouldBe(countsBefore.Predictions);
        countsAfter.Analogs.ShouldBe(countsBefore.Analogs);
        countsAfter.Audit.ShouldBeGreaterThan(countsBefore.Audit, "the audit log is append-only: the new forecasts are written, the old entries stay");

        // The flag does what it says at every start it is on for (that is why the documentation says to set it for one start): the same
        // forecasts again, under other ids, and nothing else changes.
        await second.Services.SeedDemoFeedbackIfEnabledAsync(Ct);
        var again = (await second.PredictionsAsync(demoId)).Where(row => row.CreatedAt < EndOfData).ToList();
        again.Select(row => row.Id).Intersect(seededAfter.Select(row => row.Id)).ShouldBeEmpty();
        Numbers(again).ShouldBe(Numbers(seededAfter));
        var countsThird = await second.CountsAsync();
        (countsThird.Predictions, countsThird.Analogs, countsThird.Users, countsThird.Members)
            .ShouldBe((countsAfter.Predictions, countsAfter.Analogs, countsAfter.Users, countsAfter.Members));
    }

    private static string[] Numbers(IEnumerable<PredictionRow> rows)
        => [.. rows
            .Select(row => $"{row.Author}|{row.LinkedKey}|{row.Status}|{row.P15}|{row.P50}|{row.P85}|{row.Actual}|{row.CreatedAt:O}")
            .Order(StringComparer.Ordinal)];

    private static async Task<Guid> CreateRealForecastAsync(DemoSession session, Guid projectId)
    {
        var response = await session.SendAsync(HttpMethod.Post, $"/api/v1/projects/{projectId}/forecasts", ExportRequest);
        using var json = await Planner.WebApi.IntegrationTests.Administration.AdminSupport.ExpectAsync(response, HttpStatusCode.Created);
        return json.RootElement.GetProperty("id").GetGuid();
    }

    // ---- 12: the tracker accounts

    [DockerFact]
    public async Task LinkAccounts_GivesTheAuthorsTheirAccounts_AndTheEstimatesOfTheProfileAppear()
    {
        await using var factory = _fixture.Start(FeedbackWithAccounts);
        var lead = await DemoSession.SignInAsync(factory);
        var developer = await DemoSession.SignInAsync(factory, "dev@demo.local");

        foreach (var (person, account) in new[] { (lead, "acc-1"), (developer, "acc-2") })
        {
            // The account the seed claimed, and what the page says, against the rows of the table.
            var claimed = await factory.QueryAsync(db => db.Database.SqlQueryRaw<string>(
                    "SELECT external_account_id AS \"Value\" FROM planner.tracker_person WHERE linked_user_id = {0}", person.UserId)
                .ToListAsync(Ct));
            claimed.ShouldBe([account]);

            var rows = await EstimatesOfAsync(factory, person.DemoId, person.UserId);
            using var profile = await person.GetAsync($"/api/v1/me/accuracy?projectId={person.DemoId}");
            var estimates = profile.RootElement.GetProperty("estimates");

            estimates.GetProperty("status").GetString().ShouldBe("ok", account);
            estimates.GetProperty("issueCount").GetInt32().ShouldBe(rows.Count, account);
            estimates.GetProperty("medianActualToEstimate").GetDouble()
                .ShouldBe(FeedbackJson.Median(rows.Select(row => (double)row.Actual / row.Estimate)), 1e-9, account);
            estimates.GetProperty("withinFactorShare").GetDouble()
                .ShouldBe((double)rows.Count(row => FeedbackJson.WithinFactor(row.Actual, row.Estimate)) / rows.Count, 1e-9, account);
            rows.Count.ShouldBeGreaterThanOrEqualTo(AnalyticsRules.MinSamples);

            // A claim belongs to the connection, so SMALL (on the same connection) sees it too.
            using var small = await person.GetAsync($"/api/v1/me/tracker-links/{person.SmallId}");
            small.RootElement.GetProperty("linked").GetBoolean().ShouldBeTrue(account);
        }
    }

    [DockerFact]
    public async Task LinkAccounts_LeavesAnAccountThePersonPickedThemselves_AndAResetTakesBackOnlyTheSeedsOwn()
    {
        // Before the seed starts, the team lead has claimed another account (acc-3) the way a person does.
        var first = _fixture.StartPrepared(
            FeedbackWithAccounts,
            database => DemoFeedbackSql.ExecuteAsync(
                database,
                "UPDATE planner.tracker_person SET linked_user_id = (SELECT id FROM identity.asp_net_users WHERE normalized_email = 'LEAD@DEMO.LOCAL') WHERE external_account_id = 'acc-3'"));
        Guid leadId;
        Guid developerId;
        string database;
        try
        {
            var lead = await DemoSession.SignInAsync(first);
            leadId = lead.UserId;
            developerId = (await DemoSession.SignInAsync(first, "dev@demo.local")).UserId;

            (await AccountsAsync(first, leadId)).ShouldBe(["acc-3"], "the account the team lead picked is theirs, whatever the seed would have given");
            (await AccountsAsync(first, developerId)).ShouldBe(["acc-2"]);
            (await RemovedLinksAsync(first)).ShouldBeEmpty();

            // Authors 4 and 5 got acc-4 and acc-5; the third author's acc-3 was taken, and that is a warning, not a failure.
            (await AllClaimedAccountsAsync(first)).ShouldBe(["acc-2", "acc-3", "acc-4", "acc-5"]);
            first.Logs.EventsSince(0).ShouldContain(logged => logged.Template.Contains("is taken by another user", StringComparison.Ordinal));
        }
        finally
        {
            database = await DemoFeedbackFixture.StopAsync(first);
        }

        // Start over with the reset: the seed's own claims are taken back (and made again), the team lead's own is not touched.
        await using var second = _fixture.Start(FeedbackResetWithAccounts, database);
        _ = second.CreateClient();

        (await AccountsAsync(second, leadId)).ShouldBe(["acc-3"]);
        (await AccountsAsync(second, developerId)).ShouldBe(["acc-2"]);
        var removed = await RemovedLinksAsync(second);
        removed.ShouldContain(developerId.ToString());
        removed.ShouldNotContain(leadId.ToString(), "the team lead's own claim is not the seed's");
        removed.Count.ShouldBe(3, "the claims the seed made: the developer's and those of the fourth and fifth author");
    }

    private static async Task<List<string>> AccountsAsync(DemoFeedbackApiFactory factory, Guid userId)
        => await factory.QueryAsync(db => db.Database.SqlQueryRaw<string>(
                "SELECT external_account_id AS \"Value\" FROM planner.tracker_person WHERE linked_user_id = {0}", userId)
            .ToListAsync(Ct));

    private static async Task<List<string>> AllClaimedAccountsAsync(DemoFeedbackApiFactory factory)
        => await factory.QueryAsync(db => db.Database.SqlQueryRaw<string>(
                "SELECT external_account_id AS \"Value\" FROM planner.tracker_person WHERE linked_user_id IS NOT NULL ORDER BY external_account_id")
            .ToListAsync(Ct));

    private static async Task<List<string>> RemovedLinksAsync(DemoFeedbackApiFactory factory)
        => await factory.QueryAsync(db => db.Database.SqlQueryRaw<string>(
                "SELECT target_id AS \"Value\" FROM planner.audit_log WHERE action = 'tracker_link.removed'")
            .ToListAsync(Ct));

    private static async Task<List<EstimateRow>> EstimatesOfAsync(DemoFeedbackApiFactory factory, Guid projectId, Guid userId)
        => await factory.QueryAsync(db => db.Database.SqlQuery<EstimateRow>(
                $"""
                 SELECT i.time_spent_minutes AS actual, i.original_estimate_minutes AS estimate
                 FROM planner.issue i
                 JOIN planner.tracker_person p ON p.id = i.primary_person_id
                 WHERE i.project_id = {projectId} AND i.is_eligible AND NOT i.deleted_in_tracker
                   AND i.original_estimate_minutes > 0 AND i.target_source = 'worklog' AND p.linked_user_id = {userId}
                 """)
            .ToListAsync(Ct));
}
