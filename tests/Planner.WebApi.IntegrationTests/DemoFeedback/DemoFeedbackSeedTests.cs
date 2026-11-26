using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Features.Analytics;
using Planner.Infrastructure.Persistence.Seed;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.Feedback;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.DemoFeedback;

/// <summary>
/// Plan 12, tests 5, 6, 7, 9 and 11: the demo feedback seed as the compose stack runs it (<c>Seed:Demo</c> and <c>Seed:DemoFeedback</c>).
/// Every number is checked against the rows of the table read by SQL of the test, never against the code that made the page.
/// </summary>
[Collection(DemoFeedbackTestGroup.Name)]
public class DemoFeedbackSeedTests
{
    private const int GroupSize = 3;
    private static readonly string[] ExpectedMonths = ["2026-04", "2026-05", "2026-06", "2026-07", "2026-08", "2026-09"];

    private readonly DemoFeedbackFixture _fixture;

    public DemoFeedbackSeedTests(DemoFeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Day(int year, int month, int day) => new(year, month, day, 12, 0, 0, TimeSpan.Zero);

    // ---- 5: what the pages say

    [DockerFact]
    public async Task Trust_At24Months_ShowsTheMonths_AndHidesExactlyTheOneBeforeTheLast()
    {
        var factory = _fixture.Seeded;
        var lead = await DemoSession.SignInAsync(factory);
        var rows = await factory.PredictionsAsync(lead.DemoId);

        // 44 forecasts that have an actual time (and at most two refusals, which are rows too).
        rows.Count(row => row.Status == "ok" && row.Actual is not null).ShouldBe(44);
        rows.Count(row => row.Status != "ok").ShouldBeLessThanOrEqualTo(DemoFeedbackSeeder.MaxAbstained);

        // The day the page is read: the data is from 2026-04 to 2026-09 (the demo tracker), so a window of 24 months from 2026-11 holds it all.
        var trust = await TrustAtDay.AskAsync(factory, lead.DemoId, lead.UserId, Day(2026, 11, 14), 24);

        trust.MinAuthors.ShouldBe(GroupSize);
        trust.Months.Select(month => month.Month).ShouldBe(ExpectedMonths);
        trust.Months.Select(month => month.Hidden).ShouldBe([false, false, false, false, true, false]);
        trust.Months.Select(month => month.LowData).ShouldBe([false, false, false, true, false, false]);
        trust.Months.Select(month => month.ForecastCount).ShouldBe([8, 9, 10, 4, null, 10]);
        trust.Months.Select(month => month.AuthorCount).ShouldBe([5, 5, 5, 3, null, 5]);

        // The hidden month has no number at all.
        var hidden = trust.Months.Single(month => month.Hidden);
        hidden.Month.ShouldBe("2026-08");
        (hidden.ForecastCount, hidden.AuthorCount, hidden.WithinRangeShare, hidden.MedianActualToP50).ShouldBe((null, null, null, null));

        trust.OverallExcludesHiddenGroups.ShouldBeTrue();
        trust.HiddenGroupCount.ShouldBe(1);

        // Every shown month, and the total made of the shown months, against the rows.
        var expected = ExpectedMonth.From(rows, Day(2025, 1, 1), Day(2026, 11, 14));
        expected.Select(month => month.Month).ShouldBe(ExpectedMonths);
        foreach (var month in trust.Months.Where(month => !month.Hidden))
        {
            var truth = expected.Single(candidate => candidate.Month == month.Month);
            month.ForecastCount.ShouldBe(truth.Forecasts, month.Month);
            month.AuthorCount.ShouldBe(truth.Authors, month.Month);
            month.WithinRangeShare!.Value.ShouldBe((double)truth.Within / truth.Forecasts, 1e-9, month.Month);
            month.MedianActualToP50!.Value.ShouldBe(truth.MedianRatio, 1e-9, month.Month);
        }

        var shownRows = rows
            .Where(row => row.Status == "ok" && row.Actual is not null && row.Month != "2026-08")
            .ToList();
        trust.Overall.Hidden.ShouldBeFalse();
        trust.Overall.ForecastCount.ShouldBe(shownRows.Count);
        trust.Overall.AuthorCount.ShouldBe(shownRows.Select(row => row.Author).Distinct().Count());
        trust.Overall.WithinRangeShare!.Value.ShouldBe((double)shownRows.Count(row => row.P15 <= row.Actual && row.Actual <= row.P85) / shownRows.Count, 1e-9);
        trust.Overall.MedianActualToP50!.Value.ShouldBe(FeedbackJson.Median(shownRows.Select(row => (double)row.Actual!.Value / row.P50!.Value)), 1e-9);
    }

    [DockerFact]
    public async Task Trust_WithTheDefaultWindowOfSixMonths_ShowsJuneJulyAugustAndSeptember_InNovember()
    {
        var lead = await DemoSession.SignInAsync(_fixture.Seeded);

        var trust = await TrustAtDay.AskAsync(_fixture.Seeded, lead.DemoId, lead.UserId, Day(2026, 11, 14), 6);

        // The window of six months from November begins in June: June shown, July with little data, August hidden, September shown.
        trust.Months.Select(month => (month.Month, month.Hidden, month.LowData)).ShouldBe(
        [
            ("2026-06", false, false),
            ("2026-07", false, true),
            ("2026-08", true, false),
            ("2026-09", false, false),
        ]);
    }

    [DockerFact]
    public async Task Trust_TheHiddenMonthStaysInTheWindowOfSixMonths_UntilFebruary2027()
    {
        var lead = await DemoSession.SignInAsync(_fixture.Seeded);

        foreach (var today in new[] { Day(2026, 11, 14), Day(2026, 12, 31), Day(2027, 1, 15), Day(2027, 1, 31) })
        {
            var trust = await TrustAtDay.AskAsync(_fixture.Seeded, lead.DemoId, lead.UserId, today, 6);

            trust.Months.ShouldContain(month => month.Hidden && month.Month == "2026-08", $"on {today:yyyy-MM-dd}");
            trust.HiddenGroupCount.ShouldBe(1);
        }

        // The documented limit: after January 2027 the window no longer reaches August, and the page has nothing hidden to show.
        var february = await TrustAtDay.AskAsync(_fixture.Seeded, lead.DemoId, lead.UserId, Day(2027, 2, 15), 6);
        february.Months.ShouldNotContain(month => month.Month == "2026-08");
        february.HiddenGroupCount.ShouldBe(0);
    }

    [DockerFact]
    public async Task Trust_OverHttp_HoldsNoNumberOfTheHiddenMonth_AndNoOneNamed()
    {
        var lead = await DemoSession.SignInAsync(_fixture.Seeded);
        var (today, firstMonth) = (DateTimeOffset.UtcNow, new DemoMonth(2026, 4));
        var needed = ((today.Year - firstMonth.Year) * 12) + (today.Month - firstMonth.Month) + 1;
        if (needed > 24)
        {
            Assert.Skip("The demo data is older than the longest window of the page (24 months): the page cannot show it any more.");
        }

        using var trust = await lead.GetAsync($"/api/v1/projects/{lead.DemoId}/trust?months=24");

        var months = trust.RootElement.GetProperty("months").EnumerateArray().ToArray();
        months.Select(month => month.GetProperty("month").GetString()).ShouldBe(ExpectedMonths);
        var hidden = months.Single(month => month.GetProperty("hidden").GetBoolean());
        hidden.GetProperty("month").GetString().ShouldBe("2026-08");
        foreach (var name in new[] { "forecastCount", "authorCount", "withinRangeShare", "medianActualToP50" })
        {
            hidden.GetProperty(name).ValueKind.ShouldBe(JsonValueKind.Null, name);
        }

        trust.RootElement.GetProperty("overallExcludesHiddenGroups").GetBoolean().ShouldBeTrue();
        trust.RootElement.GetProperty("hiddenGroupCount").GetInt32().ShouldBe(1);
    }

    [DockerFact]
    public async Task Accuracy_TheTeamLeadHasAProfile_TheDeveloperHasNotYet()
    {
        var factory = _fixture.Seeded;
        var lead = await DemoSession.SignInAsync(factory);
        var developer = await DemoSession.SignInAsync(factory, "dev@demo.local");
        var rows = await factory.PredictionsAsync(lead.DemoId);

        // The team lead: every forecast of theirs that has an actual time, whatever its month (the page of the profile is not k-anonymous).
        var own = rows.Where(row => row.Author == lead.UserId && row.Status == "ok" && row.Actual is not null).ToList();
        own.Count.ShouldBe(15);

        using (var profile = await lead.GetAsync($"/api/v1/me/accuracy?projectId={lead.DemoId}"))
        {
            var forecasts = profile.RootElement.GetProperty("forecasts");
            forecasts.GetProperty("status").GetString().ShouldBe("ok");
            forecasts.GetProperty("count").GetInt32().ShouldBe(15);
            forecasts.GetProperty("withinRangeShare").GetDouble().ShouldBe((double)own.Count(row => row.P15 <= row.Actual && row.Actual <= row.P85) / own.Count, 1e-9);
            forecasts.GetProperty("medianActualToP50").GetDouble().ShouldBe(FeedbackJson.Median(own.Select(row => (double)row.Actual!.Value / row.P50!.Value)), 1e-9);

            // The estimates need a confirmed tracker account: the seed does not make one unless it is asked to.
            profile.RootElement.GetProperty("estimates").GetProperty("status").GetString().ShouldBe("notLinked");
        }

        // The developer: one forecast short of a profile, and nothing of it is shown.
        rows.Count(row => row.Author == developer.UserId && row.Status == "ok" && row.Actual is not null).ShouldBe(AnalyticsRules.MinSamples - 1);
        using (var profile = await developer.GetAsync($"/api/v1/me/accuracy?projectId={developer.DemoId}"))
        {
            var forecasts = profile.RootElement.GetProperty("forecasts");
            forecasts.GetProperty("status").GetString().ShouldBe("insufficientData");
            foreach (var name in new[] { "count", "withinRangeShare", "medianActualToP50" })
            {
                forecasts.GetProperty(name).ValueKind.ShouldBe(JsonValueKind.Null, name);
            }
        }
    }

    [DockerFact]
    public async Task TeamAnalytics_IsByteForByteTheSame_WithAndWithoutTheFeedbackSeed()
    {
        var withFeedback = await DemoSession.SignInAsync(_fixture.Seeded);

        await using var plain = _fixture.Start();
        var without = await DemoSession.SignInAsync(plain);

        foreach (var grouping in new[] { "type", "component" })
        {
            var seeded = await withFeedback.GetBodyAsync($"/api/v1/projects/{withFeedback.DemoId}/analytics/estimation?groupBy={grouping}");
            var baseline = await without.GetBodyAsync($"/api/v1/projects/{without.DemoId}/analytics/estimation?groupBy={grouping}");

            seeded.ShouldBe(baseline, $"the page of the team analytics by {grouping} does not depend on the forecasts");
        }
    }

    // ---- 6: honesty

    [DockerFact]
    public async Task EveryForecast_IsAsOfTheDayItsIssueWasCreated_WithoutTheIssueOrAnythingLaterAmongItsAnalogs()
    {
        var factory = _fixture.Seeded;
        var lead = await DemoSession.SignInAsync(factory);

        var checks = await factory.QueryAsync(db => db.Database.SqlQuery<SeedCheckRow>(
                $"""
                 SELECT p.id AS id, p.as_of AS as_of, p.created_at AS created_at,
                        i.created_ext_at AS issue_created_at, i.completed_at AS issue_completed_at, i.id AS issue_id,
                        p.linked_issue_id AS linked_issue_id, p.actual_effort_minutes AS actual, i.target_minutes AS issue_active,
                        EXISTS (SELECT 1 FROM planner.prediction_analog a WHERE a.prediction_id = p.id AND a.analog_issue_id = i.id) AS own_analog
                 FROM planner.prediction p
                 JOIN planner.issue i ON i.project_id = p.project_id AND i.external_key = p.linked_external_key
                 WHERE p.project_id = {lead.DemoId}
                 """)
            .ToListAsync(Ct));

        var all = await factory.PredictionsAsync(lead.DemoId);
        checks.Count.ShouldBe(all.Count, "every forecast of the seed is linked to an issue of the project");
        checks.Count.ShouldBeGreaterThanOrEqualTo(44);

        foreach (var check in checks)
        {
            check.AsOf.ShouldBe(check.CreatedAt);
            check.AsOf.ShouldBe(check.IssueCreatedAt, "the forecast is as of the day the issue was created");
            check.AsOf.ShouldBeLessThan(check.IssueCompletedAt);
            check.LinkedIssueId.ShouldBe(check.IssueId);
            check.OwnAnalog.ShouldBeFalse("the issue itself is not among the analogs of its own forecast");
            check.Actual.ShouldBe(check.IssueActive, "the actual time is the active time of the issue");
        }

        // No analog of any forecast was completed on or after the day of the forecast.
        var leaks = await factory.QueryAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM planner.prediction_analog a JOIN planner.prediction p ON p.id = a.prediction_id WHERE a.completed_at >= p.as_of")
            .ToListAsync(Ct));
        leaks.Single().ShouldBe(0);

        // Who made them: nobody outside the project, nobody twice for one issue.
        all.Select(row => row.LinkedKey).Distinct().Count().ShouldBe(all.Count, "an issue is forecast once for the whole seed");
        all.Count(row => row.Status != "ok").ShouldBeLessThanOrEqualTo(DemoFeedbackSeeder.MaxAbstained);
    }

    // ---- 7: idempotency

    [DockerFact]
    public async Task ASecondStart_ChangesNothing()
    {
        var factory = _fixture.Seeded;
        _ = factory.CreateClient();
        var before = await factory.CountsAsync();
        before.Predictions.ShouldBeGreaterThanOrEqualTo(44);

        // The second start: the same steps, each of which finds its work done.
        await factory.Services.SeedDemoFeedbackIfEnabledAsync(Ct);
        await factory.Services.SeedDemoDataIfEnabledAsync(Ct);

        (await factory.CountsAsync()).ShouldBe(before);
    }

    // ---- 9: nothing changes without the flag

    [DockerFact]
    public async Task WithoutTheFlag_TheClockIsTheSystemsAndNoAuthorIsMade()
    {
        await using var plain = _fixture.Start();
        _ = plain.CreateClient();

        plain.Services.GetRequiredService<TimeProvider>().ShouldBeSameAs(TimeProvider.System);
        (await plain.CountAsync("planner.prediction")).ShouldBe(0);
        (await plain.CountAsync("identity.asp_net_users")).ShouldBe(2, "the team lead and the developer of the demo seed, nobody else");
        (await plain.CountAsync("planner.project_member")).ShouldBe(4);

        // And with the flag the clock is the demo clock.
        _fixture.Seeded.Services.GetRequiredService<TimeProvider>().ShouldBeOfType<DemoClock>();
    }

    // ---- 11: privacy

    [DockerFact]
    public async Task NoAnswerNoLogAndNoJournalEntry_ShowsAnInventedAuthorOrAForecastText()
    {
        var factory = _fixture.Seeded;
        var lead = await DemoSession.SignInAsync(factory);
        var rows = await factory.PredictionsAsync(lead.DemoId);

        // The log of the whole start (the seed ran inside it): numbers and nothing else.
        var titles = rows.Select(row => row.Title).Where(title => title.Length > 12).Distinct().Take(12).ToArray();
        titles.Length.ShouldBeGreaterThan(5);
        var secrets = new List<(string Label, string Secret)>
        {
            ("the demo password", DemoFeedbackApiFactory.Password),
            ("the e-mail address of the team lead", "lead@demo.local"),
        };
        secrets.AddRange(DemoFeedbackSpec.GhostAuthors.Select(author => ("an invented author's address", author.Email)));
        secrets.AddRange(DemoFeedbackSpec.GhostAuthors.Select(author => ("an invented author's name", author.DisplayName)));
        secrets.AddRange(titles.Select(title => ("the title of a forecast", title)));
        factory.Logs.EventsSince(0).ShouldNotContainSecrets([.. secrets]);

        // The seed said what it did, in numbers, and said it checked itself.
        var events = factory.Logs.EventsSince(0);
        events.ShouldContain(logged => logged.Template.StartsWith("Demo feedback seed done:", StringComparison.Ordinal));
        events.ShouldContain(logged => logged.Template.StartsWith("Demo feedback seed checked:", StringComparison.Ordinal));

        // An invented author cannot sign in with the password of the demo accounts (it has none that anybody knows).
        foreach (var author in DemoFeedbackSpec.GhostAuthors.Take(3))
        {
            var login = await lead.Client.PostAsJsonAsync("/api/v1/auth/login", new { email = author.Email, password = DemoFeedbackApiFactory.Password }, Ct);
            login.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, author.Email);
        }

        // The answers of the pages carry no person, no key of an issue and no id of a user.
        string[] forbiddenProperties = ["userId", "createdBy", "createdByUserId", "authorId", "email", "primaryPersonId", "externalAccountId", "issueKey", "linkedExternalKey"];
        foreach (var url in new[]
                 {
                     $"/api/v1/projects/{lead.DemoId}/trust?months=24",
                     $"/api/v1/me/accuracy?projectId={lead.DemoId}",
                 })
        {
            var body = await lead.GetBodyAsync(url);
            using var json = JsonDocument.Parse(body);
            AdminSupport.PropertyNames(json.RootElement).Intersect(forbiddenProperties, StringComparer.OrdinalIgnoreCase).ShouldBeEmpty(url);
            body.ShouldNotContain("DEMO-", customMessage: url);
            body.ShouldNotContain(lead.UserId.ToString(), customMessage: url);
            foreach (var author in DemoFeedbackSpec.GhostAuthors)
            {
                body.ShouldNotContain(author.Email, customMessage: url);
                body.ShouldNotContain(author.DisplayName, customMessage: url);
            }
        }

        // The journal of the project: the adding of the invented authors is there, nothing of the forecasts is.
        using var audit = await lead.GetAsync($"/api/v1/projects/{lead.DemoId}/audit?pageSize=100");
        var actions = audit.RootElement.GetProperty("items").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()!).ToArray();
        actions.ShouldContain("member.added");
        actions.ShouldNotContain(action => action.StartsWith("prediction.", StringComparison.Ordinal) || action.StartsWith("analog.", StringComparison.Ordinal)
                                                                                                    || action.StartsWith("tracker_link.", StringComparison.Ordinal));

        // And yet the forecasts did write their entries (to the table): the journal hides them, it does not lack them.
        (await factory.QueryAsync(db => db.AuditLog.CountAsync(entry => entry.Action == "prediction.created", Ct))).ShouldBeGreaterThanOrEqualTo(44);
    }

    [DockerFact]
    public async Task TheInventedAuthors_AreMembersOfDemoOnly_AndNoneOfThemHasANameFromTheTrackersDirectory()
    {
        var factory = _fixture.Seeded;
        var lead = await DemoSession.SignInAsync(factory);

        var memberCount = await factory.QueryAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM planner.project_member WHERE project_id = {0}", lead.DemoId).ToListAsync(Ct));
        memberCount.Single().ShouldBe(2 + GroupSize, "the team lead, the developer and one invented author for each place of a group");

        var smallMembers = await factory.QueryAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM planner.project_member WHERE project_id = {0}", lead.SmallId).ToListAsync(Ct));
        smallMembers.Single().ShouldBe(2, "the invented authors are not members of SMALL");

        var names = await factory.QueryAsync(db => db.Users.AsNoTracking().Select(user => user.DisplayName).ToListAsync(Ct));
        names.Intersect(Roster.People.Select(person => person.DisplayName)).ShouldBeEmpty();
    }
}
