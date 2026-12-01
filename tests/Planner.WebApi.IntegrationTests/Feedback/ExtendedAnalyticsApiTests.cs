using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

internal sealed class TimeSpreadRow
{
    public string Type { get; set; } = string.Empty;

    public int Count { get; set; }

    public int People { get; set; }

    public double Lower { get; set; }

    public double Median { get; set; }

    public double Upper { get; set; }
}

/// <summary>
/// Plan 18, block 2, over PostgreSQL and HTTP: who sees which page, the empty states, the rule of small groups, and the numbers checked
/// against calculations made here from what SQL of the test reads.
/// </summary>
[Collection(FeedbackTestGroup.Name)]
public partial class ExtendedAnalyticsApiTests
{
    private static readonly string[] Pages = ["calibration", "by-type", "data-coverage", "system-vs-human"];

    private readonly FeedbackFixture _fixture;

    public ExtendedAnalyticsApiTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(FeedbackWorld w, string page) => $"/api/v1/projects/{w.ProjectId}/analytics/{page}";

    private static async Task<string> BodyAsync(FeedbackWorld w, Registered user, string page)
        => await (await w.SendAsync(user, HttpMethod.Get, Url(w, page))).BodyAsync();

    private static async Task<JsonDocument> PageAsync(FeedbackWorld w, Registered user, string page)
        => await (await w.SendAsync(user, HttpMethod.Get, Url(w, page))).ExpectAsync(HttpStatusCode.OK);

    private static void ShouldNameNobody(string body, params Registered[] users)
    {
        foreach (var user in users)
        {
            body.ShouldNotContain(user.UserId.ToString());
            body.ShouldNotContain(user.Email);
        }

        body.ShouldNotContain("DEMO-");
        AccountId().IsMatch(body).ShouldBeFalse("no account of the tracker");
    }

    [Trait("UC", "UC-06")]
    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task Visibility_ADeveloperATeamLeadAndAStranger()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        var stranger = await w.World.Client.RegisterAsync();

        foreach (var page in Pages)
        {
            var lead = await w.SendAsync(w.Lead, HttpMethod.Get, Url(w, page));
            lead.StatusCode.ShouldBe(HttpStatusCode.OK, page);
            lead.Headers.CacheControl!.NoStore.ShouldBeTrue(page);
            await (await w.SendAsync(stranger, HttpMethod.Get, Url(w, page))).AssertProblemAsync(HttpStatusCode.NotFound, "project.not_found");
            (await w.SendAsync(null, HttpMethod.Get, Url(w, page))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized, page);
        }

        foreach (var page in new[] { "calibration", "by-type" })
        {
            (await w.SendAsync(developer, HttpMethod.Get, Url(w, page))).StatusCode.ShouldBe(HttpStatusCode.OK, page);
        }

        // The pages of the team lead, refused to a developer exactly as the estimation analytics is.
        foreach (var page in new[] { "data-coverage", "system-vs-human", "estimation?groupBy=type" })
        {
            await (await w.SendAsync(developer, HttpMethod.Get, Url(w, page))).AssertProblemAsync(HttpStatusCode.Forbidden, "project.team_lead_required");
        }
    }

    [Trait("UC", "UC-06")]
    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task WithoutForecasts_ThePagesAreEmpty_NotErrors()
    {
        var w = await _fixture.NewWorldAsync();

        using (var calibration = await PageAsync(w, w.Developers[0], "calibration"))
        {
            calibration.RootElement.GetProperty("status").GetString().ShouldBe("noData");
            calibration.RootElement.GetProperty("forecastCount").GetInt32().ShouldBe(0);
            calibration.RootElement.GetProperty("buckets").GetArrayLength().ShouldBe(0);
            calibration.RootElement.IsNullOrMissing("hiddenReason").ShouldBeTrue();
        }

        using (var byType = await PageAsync(w, w.Developers[0], "by-type"))
        {
            byType.RootElement.GetProperty("status").GetString().ShouldBe("noData");
            byType.RootElement.GetProperty("types").GetArrayLength().ShouldBe(0);
        }

        using var coverage = await PageAsync(w, w.Lead, "data-coverage");
        foreach (var type in coverage.RootElement.GetProperty("types").EnumerateArray())
        {
            type.GetProperty("forecasts").GetProperty("forecastCount").GetInt32().ShouldBe(0);
            type.GetProperty("forecasts").GetProperty("reasons").GetArrayLength().ShouldBe(0);
        }
    }

    [Trait("UC", "UC-07")]
    [DockerFact]
    public async Task CalibrationAndByType_MatchTheLinkedForecasts_AndHideWhatTooFewAuthorsMade()
    {
        var w = await _fixture.NewWorldAsync(2);
        var authors = new[] { w.Lead, w.Developers[0], w.Developers[1] };
        var issues = await w.EligibleIssuesAsync();
        var made = new List<(int P15, int P50, int P85, int Actual)>();

        for (var i = 0; i < 6; i++)
        {
            var pick = issues[i * (issues.Count - 1) / 5];
            var author = authors[i % authors.Length];
            var id = await w.CreateForecastIdAsync(author);
            using var linked = await w.LinkOkAsync(author, id, pick.Key);
            var root = linked.RootElement;
            made.Add((root.GetProperty("p15Minutes").GetInt32(), root.GetProperty("p50Minutes").GetInt32(), root.GetProperty("p85Minutes").GetInt32(), pick.TargetMinutes!.Value));
        }

        var share = (double)made.Count(m => m.P15 <= m.Actual && m.Actual <= m.P85) / made.Count;
        var median = FeedbackJson.Median(made.Select(m => (double)m.Actual / m.P50));

        var calibrationBody = await BodyAsync(w, w.Developers[0], "calibration");
        using (var calibration = JsonDocument.Parse(calibrationBody))
        {
            var root = calibration.RootElement;
            root.GetProperty("status").GetString().ShouldBe("ok");
            root.GetProperty("forecastCount").GetInt32().ShouldBe(6);
            root.GetProperty("withinRangeShare").GetDouble().ShouldBe(share, 1e-12);
            root.GetProperty("medianActualToP50").GetDouble().ShouldBe(median, 1e-9);

            // Every forecast is in the bucket its ratio belongs to, by a count made here.
            foreach (var bucket in root.GetProperty("buckets").EnumerateArray())
            {
                var from = bucket.IsNullOrMissing("from") ? 0 : bucket.GetProperty("from").GetDouble();
                var to = bucket.IsNullOrMissing("to") ? double.MaxValue : bucket.GetProperty("to").GetDouble();
                bucket.GetProperty("count").GetInt32().ShouldBe(made.Count(m => (double)m.Actual / m.P50 >= from && (double)m.Actual / m.P50 < to));
            }

            root.GetProperty("buckets").EnumerateArray().Sum(bucket => bucket.GetProperty("count").GetInt32()).ShouldBe(6);
        }

        var byTypeBody = await BodyAsync(w, w.Developers[0], "by-type");
        using (var byType = JsonDocument.Parse(byTypeBody))
        {
            var story = byType.RootElement.GetProperty("types").EnumerateArray().Single();
            story.GetProperty("type").GetString().ShouldBe("story");
            story.GetProperty("hidden").GetBoolean().ShouldBeFalse();
            story.GetProperty("forecastCount").GetInt32().ShouldBe(6);
            story.GetProperty("withinRangeShare").GetDouble().ShouldBe(share, 1e-12);
            story.GetProperty("medianActualToP50").GetDouble().ShouldBe(median, 1e-9);
        }

        ShouldNameNobody(calibrationBody, authors);
        ShouldNameNobody(byTypeBody, authors);

        // A higher bar: the same forecasts, three authors, are now a group too small.
        (await w.World.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { kMinGroup = 4 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var hidden = await PageAsync(w, w.Lead, "calibration");
        hidden.RootElement.GetProperty("status").GetString().ShouldBe("hidden");
        hidden.RootElement.GetProperty("hiddenReason").GetString().ShouldBe("smallGroup");
        foreach (var field in new[] { "forecastCount", "withinRangeShare", "medianActualToP50" })
        {
            hidden.RootElement.IsNullOrMissing(field).ShouldBeTrue(field);
        }

        hidden.RootElement.GetProperty("buckets").GetArrayLength().ShouldBe(0);

        using var hiddenTypes = await PageAsync(w, w.Lead, "by-type");
        hiddenTypes.RootElement.GetProperty("status").GetString().ShouldBe("hidden");
        hiddenTypes.RootElement.GetProperty("types").GetArrayLength().ShouldBe(0);
    }

    [Trait("UC", "UC-06")]
    [DockerFact]
    public async Task DataCoverage_MatchesTheQuartilesTheDatabaseComputes_AndCountsTheRefusals()
    {
        var w = await _fixture.NewWorldAsync(2);

        // Three authors, one forecast of a type with history, one of a type without it (a refusal).
        foreach (var author in new[] { w.Lead, w.Developers[0], w.Developers[1] })
        {
            await w.CreateForecastIdAsync(author);
            using var refused = await w.CreateForecastAsync(author, new { title = "Export download csv", issueType = "epic" });
            refused.RootElement.GetProperty("status").GetString().ShouldBe("abstained");
        }

        var rows = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<TimeSpreadRow>(
                $"""
                SELECT f.issue_type AS type, count(*)::int AS count, count(DISTINCT i.primary_person_id)::int AS people,
                       percentile_cont(0.25) WITHIN GROUP (ORDER BY i.target_minutes) AS lower,
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY i.target_minutes) AS median,
                       percentile_cont(0.75) WITHIN GROUP (ORDER BY i.target_minutes) AS upper
                FROM planner.issue i JOIN planner.issue_features f ON f.issue_id = i.id
                WHERE i.project_id = {w.ProjectId} AND i.is_eligible AND NOT i.deleted_in_tracker
                GROUP BY f.issue_type
                """).ToListAsync(Ct));
        rows.ShouldNotBeEmpty();

        var body = await BodyAsync(w, w.Lead, "data-coverage");
        using var page = JsonDocument.Parse(body);
        page.RootElement.GetProperty("status").GetString().ShouldBe("ok");
        var types = page.RootElement.GetProperty("types").EnumerateArray().ToDictionary(type => type.GetProperty("type").GetString()!);

        types.Keys.Order(StringComparer.Ordinal).ShouldBe(rows.Select(row => row.Type).Append("epic").Order(StringComparer.Ordinal));
        foreach (var row in rows)
        {
            var type = types[row.Type];
            type.GetProperty("eligibleCount").GetInt32().ShouldBe(row.Count, row.Type);
            var time = type.GetProperty("time");
            row.People.ShouldBeGreaterThanOrEqualTo(3, "every type of DEMO is worked on by enough people");
            time.GetProperty("hidden").GetBoolean().ShouldBeFalse();
            var lower = (int)Math.Round(row.Lower, MidpointRounding.AwayFromZero);
            var upper = (int)Math.Round(row.Upper, MidpointRounding.AwayFromZero);
            time.GetProperty("medianMinutes").GetInt32().ShouldBe((int)Math.Round(row.Median, MidpointRounding.AwayFromZero), row.Type);
            time.GetProperty("lowerQuartileMinutes").GetInt32().ShouldBe(lower, row.Type);
            time.GetProperty("upperQuartileMinutes").GetInt32().ShouldBe(upper, row.Type);
            time.GetProperty("interquartileRangeMinutes").GetInt32().ShouldBe(upper - lower, row.Type);
        }

        var epic = types["epic"];
        epic.GetProperty("eligibleCount").GetInt32().ShouldBe(0);
        epic.GetProperty("forecasts").GetProperty("forecastCount").GetInt32().ShouldBe(3);
        epic.GetProperty("forecasts").GetProperty("refusedShare").GetDouble().ShouldBe(1.0);
        epic.GetProperty("forecasts").GetProperty("reasons").EnumerateArray()
            .Single(reason => reason.GetProperty("reason").GetString() == "noHistory").GetProperty("share").GetDouble().ShouldBe(1.0);
        types["story"].GetProperty("forecasts").GetProperty("refusedShare").GetDouble().ShouldBe(0.0);

        ShouldNameNobody(body, w.Lead, w.Developers[0], w.Developers[1]);
    }

    [Trait("UC", "UC-06")]
    [DockerFact]
    public async Task SystemVsHuman_ComparesTheLatestIssuesWithAWorklogAndAnEstimate()
    {
        var w = await _fixture.NewWorldAsync();
        var matching = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<int>(
                $"""
                SELECT count(*)::int AS "Value" FROM planner.issue i
                WHERE i.project_id = {w.ProjectId} AND i.is_eligible AND NOT i.deleted_in_tracker
                  AND i.target_source = 'worklog' AND i.original_estimate_minutes > 0
                """).SingleAsync(Ct));
        matching.ShouldBeGreaterThan(200, "DEMO has more such issues than the sample takes");

        var body = await BodyAsync(w, w.Lead, "system-vs-human");
        using (var page = JsonDocument.Parse(body))
        {
            var root = page.RootElement;
            root.GetProperty("status").GetString().ShouldBe("ok");
            root.GetProperty("sampleSize").GetInt32().ShouldBe(200);
            var n = root.GetProperty("n").GetInt32();
            (n + root.GetProperty("refused").GetInt32()).ShouldBe(200);
            n.ShouldBeGreaterThanOrEqualTo(5);
            root.GetProperty("systemMedianRelativeError").GetDouble().ShouldBeGreaterThan(0);
            root.GetProperty("humanMedianRelativeError").GetDouble().ShouldBeGreaterThan(0);
            root.GetProperty("systemCloserShare").GetDouble().ShouldBeInRange(0, 1);
        }

        // The same history, the same answer.
        (await BodyAsync(w, w.Lead, "system-vs-human")).ShouldBe(body);
        ShouldNameNobody(body, w.Lead, w.Developers[0]);

        // DEMO has six people: a group of seven does not exist.
        (await w.World.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { kMinGroup = 7 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        using var hidden = await PageAsync(w, w.Lead, "system-vs-human");
        hidden.RootElement.GetProperty("status").GetString().ShouldBe("hidden");
        foreach (var field in new[] { "sampleSize", "n", "refused", "systemMedianRelativeError", "humanMedianRelativeError", "systemCloserShare" })
        {
            hidden.RootElement.IsNullOrMissing(field).ShouldBeTrue(field);
        }
    }

    [Trait("UC", "UC-05")]
    [DockerFact]
    public async Task MyAccuracy_HasThePointsOfTheCallersForecastsOnly()
    {
        var w = await _fixture.NewWorldAsync();
        var developer = w.Developers[0];
        var keys = FeedbackWorld.PlainCompletedKeys();
        var mine = new List<(int P15, int P50, int P85, int Actual)>();
        for (var i = 0; i < 5; i++)
        {
            var id = await w.CreateForecastIdAsync(developer);
            using var linked = await w.LinkOkAsync(developer, id, keys[i]);
            var root = linked.RootElement;
            mine.Add((root.GetProperty("p15Minutes").GetInt32(), root.GetProperty("p50Minutes").GetInt32(), root.GetProperty("p85Minutes").GetInt32(), root.GetProperty("actual").GetProperty("effortMinutes").GetInt32()));
        }

        // Somebody else's linked forecast and an own one without a fact are no points.
        var other = await w.CreateForecastIdAsync(w.Lead);
        using (await w.LinkOkAsync(w.Lead, other, keys[5]))
        {
        }

        await w.CreateForecastIdAsync(developer);

        var url = $"/api/v1/me/accuracy?projectId={w.ProjectId}";
        using (var profile = await (await w.SendAsync(developer, HttpMethod.Get, url)).ExpectAsync(HttpStatusCode.OK))
        {
            profile.RootElement.GetProperty("points").EnumerateArray()
                .Select(point => (point.GetProperty("p15Minutes").GetInt32(), point.GetProperty("p50Minutes").GetInt32(), point.GetProperty("p85Minutes").GetInt32(), point.GetProperty("actualEffortMinutes").GetInt32()))
                .ShouldBe(mine);
        }

        using var lead = await (await w.SendAsync(w.Lead, HttpMethod.Get, url)).ExpectAsync(HttpStatusCode.OK);
        lead.RootElement.GetProperty("points").GetArrayLength().ShouldBe(0, "one forecast is not enough for a chart of one's own");
    }

    [GeneratedRegex(@"\bacc-\d\b")]
    private static partial Regex AccountId();
}
