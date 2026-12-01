using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

internal sealed class GroupRow
{
    public string Value { get; set; } = string.Empty;

    public int Active { get; set; }

    public int Estimate { get; set; }

    public Guid? Person { get; set; }
}

internal sealed class StoredForecast
{
    public string Month { get; set; } = string.Empty;

    public Guid Author { get; set; }

    public int Actual { get; set; }

    public int P15 { get; set; }

    public int P50 { get; set; }

    public int P85 { get; set; }

    public bool Within => P15 <= Actual && Actual <= P85;
}

/// <summary>
/// Plan 10, tests 10 and 11: the two anonymous pages. A group that too few people stand behind must come back without a single number,
/// and what is shown must equal a calculation made here from rows read with SQL of the test.
/// </summary>
[Collection(FeedbackTestGroup.Name)]
public class TrustAndAnalyticsApiTests
{
    private readonly FeedbackFixture _fixture;

    public TrustAndAnalyticsApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int month, int day) => new(2026, month, day, 10, 0, 0, TimeSpan.Zero);

    private static string TrustUrl(FeedbackWorld w, int? months = null) => $"/api/v1/projects/{w.ProjectId}/trust" + (months is null ? string.Empty : $"?months={months}");

    private static string EstimationUrl(FeedbackWorld w, string groupBy) => $"/api/v1/projects/{w.ProjectId}/analytics/estimation?groupBy={groupBy}";

    private sealed record Made(string Month, Registered Author, int P15, int P50, int P85, int Actual)
    {
        public bool Within => P15 <= Actual && Actual <= P85;
    }

    // ---- 10. can I trust it -----------------------------------------------------------------------------------------------

    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task Trust_ShowsAMonthOfThreeAuthors_HidesAMonthOfTwo_AndNamesNoOne()
    {
        var w = await _fixture.NewWorldAsync(2);
        var (lead, first, second) = (w.Lead, w.Developers[0], w.Developers[1]);
        var issues = await w.EligibleIssuesAsync();

        // August: three authors, two forecasts each. September: two authors, two each. April: one author, two.
        var plan = new List<(int Month, Registered Author)>
        {
            (8, lead), (8, first), (8, second), (8, lead), (8, first), (8, second),
            (9, lead), (9, first), (9, lead), (9, first),
            (4, lead), (4, lead),
        };

        var made = new List<Made>();
        try
        {
            for (var i = 0; i < plan.Count; i++)
            {
                var pick = issues[i * (issues.Count - 1) / (plan.Count - 1)];
                _fixture.Factory.Time.Set(At(plan[i].Month, 15));
                var id = await w.CreateForecastIdAsync(plan[i].Author);
                using var linked = await w.LinkOkAsync(plan[i].Author, id, pick.Key);
                var root = linked.RootElement;
                made.Add(new Made($"2026-{plan[i].Month:00}", plan[i].Author, root.GetProperty("p15Minutes").GetInt32(), root.GetProperty("p50Minutes").GetInt32(), root.GetProperty("p85Minutes").GetInt32(), pick.TargetMinutes!.Value));
            }

            _fixture.Factory.Time.Set(At(10, 20));

            var august = made.Where(m => m.Month == "2026-08").ToList();
            // September is hidden (two authors): the whole window is made of the shown month, August, only.
            var window = august;

            var raw = await (await w.SendAsync(first, HttpMethod.Get, TrustUrl(w, 3))).BodyAsync();
            using var json = JsonDocument.Parse(raw);
            var trust = json.RootElement;
            trust.GetProperty("nominalCoverage").GetDouble().ShouldBe(0.7);
            trust.GetProperty("minAuthors").GetInt32().ShouldBe(3);
            trust.GetProperty("windowMonths").GetInt32().ShouldBe(3);

            var months = trust.GetProperty("months").EnumerateArray().ToList();
            months.Select(month => month.GetProperty("month").GetString()).ShouldBe(["2026-08", "2026-09"], "April is outside the window and October has no forecasts");

            var shown = months[0];
            shown.GetProperty("hidden").GetBoolean().ShouldBeFalse();
            shown.GetProperty("lowData").GetBoolean().ShouldBeFalse();
            shown.GetProperty("forecastCount").GetInt32().ShouldBe(6);
            shown.GetProperty("authorCount").GetInt32().ShouldBe(3);
            shown.GetProperty("withinRangeShare").GetDouble().ShouldBe((double)august.Count(m => m.Within) / 6, 1e-12);
            shown.GetProperty("medianActualToP50").GetDouble().ShouldBe(FeedbackJson.Median(august.Select(m => (double)m.Actual / m.P50)), 1e-9);

            var hidden = months[1];
            hidden.GetProperty("hidden").GetBoolean().ShouldBeTrue();
            hidden.GetProperty("lowData").GetBoolean().ShouldBeFalse();
            foreach (var field in new[] { "forecastCount", "authorCount", "withinRangeShare", "medianActualToP50" })
            {
                hidden.IsNullOrMissing(field).ShouldBeTrue($"a hidden month must not tell its {field}");
            }

            var overall = trust.GetProperty("overall");
            overall.GetProperty("hidden").GetBoolean().ShouldBeFalse();
            overall.GetProperty("forecastCount").GetInt32().ShouldBe(6, "the two forecast pairs of the hidden September are not in the whole window");
            overall.GetProperty("authorCount").GetInt32().ShouldBe(3);
            overall.GetProperty("withinRangeShare").GetDouble().ShouldBe((double)window.Count(m => m.Within) / 6, 1e-12);
            overall.GetProperty("medianActualToP50").GetDouble().ShouldBe(FeedbackJson.Median(window.Select(m => (double)m.Actual / m.P50)), 1e-9);
            trust.GetProperty("overallExcludesHiddenGroups").GetBoolean().ShouldBeTrue();
            trust.GetProperty("hiddenGroupCount").GetInt32().ShouldBe(1);

            // Nothing of the hidden month can be worked out: the whole window minus the shown months is nothing ...
            overall.GetProperty("forecastCount").GetInt32().ShouldBe(shown.GetProperty("forecastCount").GetInt32());
            overall.GetProperty("withinRangeShare").GetDouble().ShouldBe(shown.GetProperty("withinRangeShare").GetDouble(), 1e-12);
            overall.GetProperty("medianActualToP50").GetDouble().ShouldBe(shown.GetProperty("medianActualToP50").GetDouble(), 1e-12);

            // ... and a forecast more in the hidden month changes not one byte of the answer (the clock does not move).
            _fixture.Factory.Time.Set(At(9, 16));
            var extra = await w.CreateForecastIdAsync(lead);
            using (await w.LinkOkAsync(lead, extra, issues[0].Key))
            {
            }

            _fixture.Factory.Time.Set(At(10, 20));
            (await (await w.SendAsync(first, HttpMethod.Get, TrustUrl(w, 3))).BodyAsync()).ShouldBe(raw, "the hidden month leaves no trace in the answer");

            // Nobody, no issue and no forecast in the answer.
            foreach (var user in new[] { lead, first, second })
            {
                raw.ShouldNotContain(user.UserId.ToString());
                raw.ShouldNotContain(user.Email);
            }

            raw.ShouldNotContain("DEMO-");
            AdminSupport.PropertyNames(trust).Select(name => name.ToLowerInvariant())
                .ShouldNotContain(name => name.Contains("user") || name.Contains("key") || name.Contains("created") || name.Contains("issue") || name.Contains("forecastid"));

            // The team lead reads the same page.
            (await (await w.SendAsync(lead, HttpMethod.Get, TrustUrl(w, 3))).BodyAsync()).ShouldBe(raw);

            // A longer window reaches April, which one author makes: hidden.
            using var wide = await (await w.SendAsync(first, HttpMethod.Get, TrustUrl(w, 7))).ExpectAsync(HttpStatusCode.OK);
            var april = wide.RootElement.GetProperty("months").EnumerateArray().Single(month => month.GetProperty("month").GetString() == "2026-04");
            april.GetProperty("hidden").GetBoolean().ShouldBeTrue();
            april.IsNullOrMissing("forecastCount").ShouldBeTrue();
            wide.RootElement.GetProperty("overall").GetProperty("forecastCount").GetInt32().ShouldBe(6, "April and September are hidden, so only August is in the whole window");
            wide.RootElement.GetProperty("hiddenGroupCount").GetInt32().ShouldBe(2);
            wide.RootElement.GetProperty("overallExcludesHiddenGroups").GetBoolean().ShouldBeTrue();

            // October alone: nothing made, nothing to hide.
            using var october = await (await w.SendAsync(first, HttpMethod.Get, TrustUrl(w, 1))).ExpectAsync(HttpStatusCode.OK);
            october.RootElement.GetProperty("months").GetArrayLength().ShouldBe(0);
            october.RootElement.GetProperty("overall").GetProperty("forecastCount").GetInt32().ShouldBe(0);
            october.RootElement.GetProperty("hiddenGroupCount").GetInt32().ShouldBe(0);
            october.RootElement.GetProperty("overallExcludesHiddenGroups").GetBoolean().ShouldBeFalse();
        }
        finally
        {
            _fixture.Factory.Time.Set(null);
        }
    }

    /// <summary>
    /// The whole window is checked against the table read by SQL of the test, with a hidden month made as lopsided as possible
    /// (the shortest issues), so that a median taken over it would be visibly different.
    /// </summary>
    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task Trust_Overall_IsComputedFromTheShownMonthsOnly_CheckedAgainstTheTable()
    {
        var w = await _fixture.NewWorldAsync(2);
        var authors = new[] { w.Lead, w.Developers[0], w.Developers[1] };
        var issues = await w.EligibleIssuesAsync();
        var middle = issues.Count / 2;

        // July and August: three authors each (shown). September: two authors with the shortest issues (hidden), all on one side of the median.
        var plan = new List<(int Month, Registered Author, int Issue)>
        {
            (7, authors[0], middle), (7, authors[1], middle + 3), (7, authors[2], middle - 3), (7, authors[0], middle + 6),
            (8, authors[0], middle + 1), (8, authors[1], middle - 1), (8, authors[2], middle + 4), (8, authors[1], middle - 5),
            (9, authors[0], 0), (9, authors[1], 1), (9, authors[0], 2), (9, authors[1], 3),
        };

        try
        {
            foreach (var (month, author, issue) in plan)
            {
                _fixture.Factory.Time.Set(At(month, 12));
                var id = await w.CreateForecastIdAsync(author);
                using var linked = await w.LinkOkAsync(author, id, issues[issue].Key);
            }

            _fixture.Factory.Time.Set(At(10, 3));

            var stored = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<StoredForecast>(
                    $"""
                    SELECT to_char(created_at AT TIME ZONE 'UTC', 'YYYY-MM') AS month, created_by_user_id AS author,
                           actual_effort_minutes AS actual, p15_minutes AS p15, p50_minutes AS p50, p85_minutes AS p85
                    FROM planner.prediction
                    WHERE project_id = {w.ProjectId} AND status = 'ok' AND actual_effort_minutes IS NOT NULL
                    """)
                .ToListAsync(Ct));
            stored.Count.ShouldBe(12);

            var shownMonths = stored.GroupBy(row => row.Month).Where(group => group.Select(row => row.Author).Distinct().Count() >= 3).Select(group => group.Key).Order().ToList();
            shownMonths.ShouldBe(["2026-07", "2026-08"], "September has two authors");
            var inOverall = stored.Where(row => shownMonths.Contains(row.Month)).ToList();
            var everything = stored;

            using var answer = await (await w.SendAsync(w.Lead, HttpMethod.Get, TrustUrl(w, 4))).ExpectAsync(HttpStatusCode.OK);
            var overall = answer.RootElement.GetProperty("overall");

            overall.GetProperty("forecastCount").GetInt32().ShouldBe(inOverall.Count);
            overall.GetProperty("authorCount").GetInt32().ShouldBe(inOverall.Select(row => row.Author).Distinct().Count());
            overall.GetProperty("withinRangeShare").GetDouble().ShouldBe((double)inOverall.Count(row => row.Within) / inOverall.Count, 1e-12);
            var expectedMedian = FeedbackJson.Median(inOverall.Select(row => (double)row.Actual / row.P50));
            overall.GetProperty("medianActualToP50").GetDouble().ShouldBe(expectedMedian, 1e-9);

            // The check has teeth: over every forecast the median would have been another number.
            Math.Abs(FeedbackJson.Median(everything.Select(row => (double)row.Actual / row.P50)) - expectedMedian).ShouldBeGreaterThan(1e-9);

            answer.RootElement.GetProperty("hiddenGroupCount").GetInt32().ShouldBe(1);
            answer.RootElement.GetProperty("overallExcludesHiddenGroups").GetBoolean().ShouldBeTrue();

            // What can be subtracted: the whole window against the shown months, count by count and within-count by within-count.
            var shown = answer.RootElement.GetProperty("months").EnumerateArray().Where(month => !month.GetProperty("hidden").GetBoolean()).ToList();
            shown.Count.ShouldBe(2);
            (overall.GetProperty("forecastCount").GetInt32() - shown.Sum(month => month.GetProperty("forecastCount").GetInt32())).ShouldBe(0);
            var withinOfShown = shown.Sum(month => month.GetProperty("withinRangeShare").GetDouble() * month.GetProperty("forecastCount").GetInt32());
            (overall.GetProperty("withinRangeShare").GetDouble() * overall.GetProperty("forecastCount").GetInt32() - withinOfShown).ShouldBe(0, 1e-9);

            // And the hidden month is a name with a flag, nothing else.
            var september = answer.RootElement.GetProperty("months").EnumerateArray().Single(month => month.GetProperty("month").GetString() == "2026-09");
            september.EnumerateObject().Where(property => property.Name is not ("month" or "hidden" or "lowData"))
                .ShouldAllBe(property => property.Value.ValueKind == JsonValueKind.Null);
        }
        finally
        {
            _fixture.Factory.Time.Set(null);
        }
    }

    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task Trust_DefaultWindowIsSixMonths_AndOnlyMembersMayRead()
    {
        var w = await _fixture.NewWorldAsync();
        var stranger = await w.World.Client.RegisterAsync();

        using var empty = await (await w.SendAsync(w.Developers[0], HttpMethod.Get, TrustUrl(w))).ExpectAsync(HttpStatusCode.OK);
        empty.RootElement.GetProperty("windowMonths").GetInt32().ShouldBe(6);
        empty.RootElement.GetProperty("months").GetArrayLength().ShouldBe(0);
        empty.RootElement.GetProperty("overall").GetProperty("forecastCount").GetInt32().ShouldBe(0);

        await (await w.SendAsync(stranger, HttpMethod.Get, TrustUrl(w))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        (await w.SendAsync(null, HttpMethod.Get, TrustUrl(w))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await (await w.SendAsync(w.Lead, HttpMethod.Get, TrustUrl(w, 0))).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "months", "out_of_range");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, TrustUrl(w, 25))).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "months", "out_of_range");
    }

    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task Trust_GroupSizeFollowsTheProjectSetting()
    {
        var w = await _fixture.NewWorldAsync(1);
        var issues = await w.EligibleIssuesAsync();
        try
        {
            // Two authors, ten forecasts in one month: with the default of three they are hidden ...
            _fixture.Factory.Time.Set(At(9, 10));
            for (var i = 0; i < 5; i++)
            {
                foreach (var author in new[] { w.Lead, w.Developers[0] })
                {
                    var id = await w.CreateForecastIdAsync(author);
                    using var linked = await w.LinkOkAsync(author, id, issues[i * 10].Key);
                }
            }

            _fixture.Factory.Time.Set(At(9, 20));
            using (var hidden = await (await w.SendAsync(w.Lead, HttpMethod.Get, TrustUrl(w, 1))).ExpectAsync(HttpStatusCode.OK))
            {
                // The month is hidden, so the whole window has nothing of it: it is empty, and the answer says what was left out.
                var months = hidden.RootElement.GetProperty("months").EnumerateArray().Single();
                months.GetProperty("hidden").GetBoolean().ShouldBeTrue();
                months.IsNullOrMissing("forecastCount").ShouldBeTrue();
                hidden.RootElement.GetProperty("overall").GetProperty("forecastCount").GetInt32().ShouldBe(0);
                hidden.RootElement.GetProperty("overallExcludesHiddenGroups").GetBoolean().ShouldBeTrue();
                hidden.RootElement.GetProperty("hiddenGroupCount").GetInt32().ShouldBe(1);
            }

            // ... and the setting of the project raises the bar, never lowers it below three.
            (await w.World.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { kMinGroup = 5 })).StatusCode.ShouldBe(HttpStatusCode.OK);
            using var stricter = await (await w.SendAsync(w.Lead, HttpMethod.Get, TrustUrl(w, 1))).ExpectAsync(HttpStatusCode.OK);
            stricter.RootElement.GetProperty("minAuthors").GetInt32().ShouldBe(5);
        }
        finally
        {
            _fixture.Factory.Time.Set(null);
        }
    }

    // ---- 11. team analytics ------------------------------------------------------------------------------------------------

    private Task<List<GroupRow>> RowsAsync(FeedbackWorld w, string groupBy)
        => _fixture.Factory.QueryAsync(db => groupBy == "type"
            ? db.Database.SqlQuery<GroupRow>(
                    $"""
                    SELECT f.issue_type AS value, i.time_spent_minutes AS active, i.original_estimate_minutes AS estimate, i.primary_person_id AS person
                    FROM planner.issue i JOIN planner.issue_features f ON f.issue_id = i.id
                    WHERE i.project_id = {w.ProjectId} AND i.is_eligible AND NOT i.deleted_in_tracker AND i.original_estimate_minutes > 0 AND i.target_source = 'worklog'
                    """)
                .ToListAsync(Ct)
            : db.Database.SqlQuery<GroupRow>(
                    $"""
                    SELECT c AS value, i.time_spent_minutes AS active, i.original_estimate_minutes AS estimate, i.primary_person_id AS person
                    FROM planner.issue i JOIN planner.issue_features f ON f.issue_id = i.id
                    CROSS JOIN LATERAL unnest(f.components) AS c
                    WHERE i.project_id = {w.ProjectId} AND i.is_eligible AND NOT i.deleted_in_tracker AND i.original_estimate_minutes > 0 AND i.target_source = 'worklog'
                    """)
                .ToListAsync(Ct));

    /// <summary>Checks the answer group by group against the rows, and the order of the groups.</summary>
    private static void ShouldMatch(JsonElement answer, List<GroupRow> rows, int minPersons)
    {
        answer.GetProperty("minPersons").GetInt32().ShouldBe(minPersons);
        answer.GetProperty("factor").GetDouble().ShouldBe(1.5);

        var expected = rows.GroupBy(row => row.Value).Select(group => new
        {
            Value = group.Key,
            Count = group.Count(),
            Persons = group.Where(row => row.Person is not null).Select(row => row.Person).Distinct().Count(),
            Median = FeedbackJson.Median(group.Select(row => (double)row.Active / row.Estimate)),
            Within = group.Count(row => FeedbackJson.WithinFactor(row.Active, row.Estimate)),
        }).ToList();

        var groups = answer.GetProperty("groups").EnumerateArray().ToList();
        groups.Select(group => group.GetProperty("value").GetString()).Order(StringComparer.Ordinal)
            .ShouldBe(expected.Select(group => group.Value).Order(StringComparer.Ordinal));

        foreach (var want in expected)
        {
            var got = groups.Single(group => group.GetProperty("value").GetString() == want.Value);
            if (want.Persons < minPersons)
            {
                got.GetProperty("hidden").GetBoolean().ShouldBeTrue(want.Value);
                foreach (var field in new[] { "lowData", "issueCount", "personCount", "medianActualToEstimate", "withinFactorShare" })
                {
                    got.IsNullOrMissing(field).ShouldBeTrue($"'{want.Value}' has {want.Persons} people and must not tell its {field}");
                }
            }
            else
            {
                got.GetProperty("hidden").GetBoolean().ShouldBeFalse(want.Value);
                got.GetProperty("issueCount").GetInt32().ShouldBe(want.Count, want.Value);
                got.GetProperty("personCount").GetInt32().ShouldBe(want.Persons, want.Value);
                got.GetProperty("lowData").GetBoolean().ShouldBe(want.Count < 5, want.Value);
                got.GetProperty("medianActualToEstimate").GetDouble().ShouldBe(want.Median, 1e-9, want.Value);
                got.GetProperty("withinFactorShare").GetDouble().ShouldBe((double)want.Within / want.Count, 1e-12, want.Value);
            }
        }

        // Shown groups first (most issues, then name), hidden ones at the end by name.
        var order = groups.Select(group => group.GetProperty("value").GetString()!).ToList();
        var shownFirst = expected.Where(group => group.Persons >= minPersons).OrderByDescending(group => group.Count).ThenBy(group => group.Value, StringComparer.Ordinal)
            .Concat(expected.Where(group => group.Persons < minPersons).OrderBy(group => group.Value, StringComparer.Ordinal))
            .Select(group => group.Value);
        order.ShouldBe(shownFirst);
    }

    [Trait("UC", "UC-06")]
    [DockerFact]
    public async Task Estimation_ByType_OnDemo_GivesThreeShownGroups_AndTheIssuesAddUp()
    {
        var w = await _fixture.NewWorldAsync();
        var rows = await RowsAsync(w, "type");
        var estimated = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<int>(
                $"SELECT count(*)::int AS \"Value\" FROM planner.issue WHERE project_id = {w.ProjectId} AND is_eligible AND NOT deleted_in_tracker AND original_estimate_minutes > 0 AND target_source = 'worklog'")
            .SingleAsync(Ct));

        using var answer = await (await w.SendAsync(w.Lead, HttpMethod.Get, EstimationUrl(w, "type"))).ExpectAsync(HttpStatusCode.OK);

        answer.RootElement.GetProperty("groupBy").GetString().ShouldBe("type");
        var groups = answer.RootElement.GetProperty("groups").EnumerateArray().ToList();
        groups.Count.ShouldBe(3);
        groups.ShouldAllBe(group => !group.GetProperty("hidden").GetBoolean());
        groups.Sum(group => group.GetProperty("issueCount").GetInt32()).ShouldBe(estimated);
        rows.Count.ShouldBe(estimated);
        ShouldMatch(answer.RootElement, rows, 3);
    }

    [Trait("UC", "UC-06")]
    [DockerFact]
    public async Task Estimation_ByComponent_HidesTheGroupsOfTwoPeople_WithNoNumberAtAll()
    {
        var w = await _fixture.NewWorldAsync();

        using (var natural = await (await w.SendAsync(w.Lead, HttpMethod.Get, EstimationUrl(w, "component"))).ExpectAsync(HttpStatusCode.OK))
        {
            natural.RootElement.GetProperty("groups").GetArrayLength().ShouldBe(12);
            ShouldMatch(natural.RootElement, await RowsAsync(w, "component"), 3);
        }

        // Two components made by hand: "duo" is the work of two people, "trio" of three.
        await CraftComponentAsync(w, "crafted-duo", ("acc-1", 2), ("acc-2", 2));
        await CraftComponentAsync(w, "crafted-trio", ("acc-3", 1), ("acc-4", 1), ("acc-5", 1));

        var rows = await RowsAsync(w, "component");
        rows.Count(row => row.Value == "crafted-duo").ShouldBe(4);
        rows.Count(row => row.Value == "crafted-trio").ShouldBe(3);

        var raw = await (await w.SendAsync(w.Lead, HttpMethod.Get, EstimationUrl(w, "component"))).BodyAsync();
        using var json = JsonDocument.Parse(raw);
        ShouldMatch(json.RootElement, rows, 3);

        var groups = json.RootElement.GetProperty("groups").EnumerateArray().ToList();
        var duo = groups.Single(group => group.GetProperty("value").GetString() == "crafted-duo");
        duo.GetProperty("hidden").GetBoolean().ShouldBeTrue();
        duo.EnumerateObject().Where(property => property.Name != "value" && property.Name != "hidden")
            .ShouldAllBe(property => property.Value.ValueKind == JsonValueKind.Null, "nothing but the name and the fact that it is hidden");
        var trio = groups.Single(group => group.GetProperty("value").GetString() == "crafted-trio");
        trio.GetProperty("hidden").GetBoolean().ShouldBeFalse();
        trio.GetProperty("issueCount").GetInt32().ShouldBe(3);
        trio.GetProperty("personCount").GetInt32().ShouldBe(3);
        trio.GetProperty("lowData").GetBoolean().ShouldBeTrue();

        // The project can ask for more people behind a group.
        (await w.World.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { kMinGroup = 5 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var stricter = await (await w.SendAsync(w.Lead, HttpMethod.Get, EstimationUrl(w, "component"))).ExpectAsync(HttpStatusCode.OK);
        ShouldMatch(stricter.RootElement, rows, 5);
        stricter.RootElement.GetProperty("groups").EnumerateArray()
            .Single(group => group.GetProperty("value").GetString() == "crafted-trio").GetProperty("hidden").GetBoolean().ShouldBeTrue();
    }

    [Trait("UC", "UC-06")]
    [DockerFact]
    public async Task Estimation_NeedsATeamLead_AndAKnownGrouping()
    {
        var w = await _fixture.NewWorldAsync();
        var stranger = await w.World.Client.RegisterAsync();

        await (await w.SendAsync(w.Developers[0], HttpMethod.Get, EstimationUrl(w, "type"))).AssertProblemAsync(HttpStatusCode.Forbidden, "project.team_lead_required");
        await (await w.SendAsync(stranger, HttpMethod.Get, EstimationUrl(w, "type"))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
        (await w.SendAsync(null, HttpMethod.Get, EstimationUrl(w, "type"))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await (await w.SendAsync(w.Lead, HttpMethod.Get, EstimationUrl(w, "foo"))).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "groupBy", "invalid");
        await (await w.SendAsync(w.Lead, HttpMethod.Get, $"/api/v1/projects/{w.ProjectId}/analytics/estimation")).AssertProblemAsync(HttpStatusCode.BadRequest, "validation.failed", "groupBy", "required");
    }

    [Trait("UC", "UC-06")]
    [DockerFact]
    public async Task Estimation_NamesNoPerson_InAnyGroup()
    {
        var w = await _fixture.NewWorldAsync();

        foreach (var groupBy in new[] { "type", "component" })
        {
            var raw = await (await w.SendAsync(w.Lead, HttpMethod.Get, EstimationUrl(w, groupBy))).BodyAsync();
            using var json = JsonDocument.Parse(raw);

            AdminSupport.ShouldNotExposePeople(json);
            System.Text.RegularExpressions.Regex.IsMatch(raw, @"\bacc-\d\b").ShouldBeFalse("an account id");
            raw.ShouldNotContain(w.Developers[0].UserId.ToString());
            foreach (var name in new[] { "Olena", "Taras", "Iryna", "Andrii", "Maryna", "Dmytro" })
            {
                raw.ShouldNotContain(name);
            }
        }
    }

    /// <summary>Gives the issues of the accounts, as many as listed for each, one component of their own.</summary>
    private async Task CraftComponentAsync(FeedbackWorld w, string component, params (string Account, int Count)[] parts)
    {
        foreach (var (account, count) in parts)
        {
            var ids = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<Guid>(
                    $"""
                    SELECT i.id AS "Value" FROM planner.issue i
                    JOIN planner.tracker_person p ON p.id = i.primary_person_id
                    WHERE i.project_id = {w.ProjectId} AND p.external_account_id = {account}
                      AND i.is_eligible AND NOT i.deleted_in_tracker AND i.original_estimate_minutes > 0 AND i.target_source = 'worklog'
                      AND NOT EXISTS (SELECT 1 FROM planner.issue_features f WHERE f.issue_id = i.id AND (f.components && ARRAY['crafted-duo']::text[] OR f.components && ARRAY['crafted-trio']::text[]))
                    ORDER BY i.external_key
                    LIMIT {count}
                    """)
                .ToListAsync(Ct));
            ids.Count.ShouldBe(count, $"{account} needs {count} issues for '{component}'");

            await _fixture.Factory.QueryAsync(async db =>
            {
                await db.Database.ExecuteSqlAsync($"UPDATE planner.issue_features SET components = ARRAY[{component}]::text[] WHERE issue_id = ANY({ids.ToArray()})", Ct);
                return 0;
            });
        }
    }
}
