using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.Administration;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Feedback;

internal sealed class AuditRow
{
    public string Action { get; set; } = string.Empty;

    public string? Details { get; set; }
}

/// <summary>
/// Plan 10, test 12: privacy across the whole of the plan. One project goes through every function (searching people, claiming and
/// revoking an account, linking and unlinking forecasts, the profile, both anonymous pages) and then the answers, the logs and the audit
/// log are searched for what must not be there: accounts, names of people, e-mail addresses, the text of a forecast.
/// </summary>
[Collection(FeedbackTestGroup.Name)]
[Trait("UC", "UC-05")]
public class FeedbackPrivacyTests
{
    private const string PrivateTitle = "Zebra-Private export of the quokka archive";

    private static readonly string[] ForbiddenProperties =
        ["primaryPersonId", "personId", "externalAccountId", "accountId", "trackerPersonId", "assignee", "assigneeId", "email", "createdBy", "createdByUserId", "authorId"];

    private readonly FeedbackFixture _fixture;

    public FeedbackPrivacyTests(FeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] RosterNames => [.. Roster.People.Select(person => person.DisplayName)];

    [DockerFact]
    public async Task NoAnswerNoLogAndNoAuditRecordOfPlan10_ShowsAnAccountANameOrAnAddress()
    {
        var w = await _fixture.NewWorldAsync(2);
        var (first, second) = (w.Developers[0], w.Developers[1]);
        var mark = _fixture.Factory.Logs.Mark();
        var answers = new List<(string What, string Body)>();

        async Task<string> Record(string what, HttpResponseMessage response, HttpStatusCode expected)
        {
            var body = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.ShouldBe(expected, $"{what}: {body}");
            answers.Add((what, body));
            return body;
        }

        // Finding and claiming an account. The candidates are the one answer that names people (that is what it is for).
        var candidates = await (await w.SendAsync(first, HttpMethod.Get, $"/api/v1/me/tracker-links/{w.ProjectId}/candidates?q=Olena")).BodyAsync();
        candidates.ShouldContain("Olena Kovalenko");

        await Record("putTrackerLink", await w.SendAsync(first, HttpMethod.Put, $"/api/v1/me/tracker-links/{w.ProjectId}", new { externalAccountId = "acc-1" }), HttpStatusCode.OK);
        await Record("getTrackerLink", await w.SendAsync(first, HttpMethod.Get, $"/api/v1/me/tracker-links/{w.ProjectId}"), HttpStatusCode.OK);
        await w.LinkAccountAsync(second, "acc-2");
        await Record("listProjectTrackerLinks", await w.SendAsync(w.Lead, HttpMethod.Get, $"/api/v1/projects/{w.ProjectId}/tracker-links"), HttpStatusCode.OK);
        await Record("revokeTrackerLink", await w.SendAsync(w.Lead, HttpMethod.Delete, $"/api/v1/projects/{w.ProjectId}/tracker-links/{second.UserId}"), HttpStatusCode.NoContent);
        await w.LinkAccountAsync(second, "acc-2");

        // Forecasts: linked to an open issue, unlinked, linked to a completed one.
        var title = PrivateTitle;
        var forecastId = await w.CreateForecastIdAsync(first, FeedbackWorld.ExportRequest(title: title));
        await Record("linkForecast (open)", await w.LinkAsync(first, forecastId, FeedbackWorld.OpenKeys()[4]), HttpStatusCode.OK);
        await Record("unlinkForecast", await w.UnlinkAsync(first, forecastId), HttpStatusCode.OK);
        await Record("linkForecast (completed)", await w.LinkAsync(first, forecastId, FeedbackWorld.PlainCompletedKeys()[0]), HttpStatusCode.OK);
        await Record("getForecast", await w.SendAsync(first, HttpMethod.Get, w.ForecastsUrl($"/{forecastId}")), HttpStatusCode.OK);
        await Record("listForecasts", await w.SendAsync(first, HttpMethod.Get, w.ForecastsUrl()), HttpStatusCode.OK);

        // The profile of its owner, the trust page, the team analytics.
        await Record("getMyAccuracy (developer)", await w.SendAsync(first, HttpMethod.Get, $"/api/v1/me/accuracy?projectId={w.ProjectId}"), HttpStatusCode.OK);
        await Record("getMyAccuracy (team lead)", await w.SendAsync(w.Lead, HttpMethod.Get, $"/api/v1/me/accuracy?projectId={w.ProjectId}"), HttpStatusCode.OK);
        await Record("getTrust", await w.SendAsync(first, HttpMethod.Get, $"/api/v1/projects/{w.ProjectId}/trust"), HttpStatusCode.OK);
        await Record("getEstimationAnalytics (type)", await w.SendAsync(w.Lead, HttpMethod.Get, $"/api/v1/projects/{w.ProjectId}/analytics/estimation?groupBy=type"), HttpStatusCode.OK);
        await Record("getEstimationAnalytics (component)", await w.SendAsync(w.Lead, HttpMethod.Get, $"/api/v1/projects/{w.ProjectId}/analytics/estimation?groupBy=component"), HttpStatusCode.OK);

        var people = new[] { w.Lead, first, second };
        foreach (var (what, body) in answers.Where(answer => answer.Body.Length > 0))
        {
            using var json = JsonDocument.Parse(body);
            AdminSupport.PropertyNames(json.RootElement).Intersect(ForbiddenProperties, StringComparer.OrdinalIgnoreCase)
                .ShouldBeEmpty($"{what} must not carry a property that names a person");
            // A generated id can end a segment with "acc", so the account ids are looked for as whole words (acc-1 ... acc-6).
            System.Text.RegularExpressions.Regex.IsMatch(body, @"\bacc-\d\b").ShouldBeFalse(what);
            body.ShouldNotContain("bot-automation", customMessage: what);
            foreach (var name in RosterNames)
            {
                body.ShouldNotContain(name, customMessage: what);
            }

            foreach (var person in people)
            {
                body.ShouldNotContain(person.Email, customMessage: what);
            }
        }

        // The logs of the host: no name found by the search, not even the text typed, and no account.
        _fixture.Factory.Logs.EventsSince(mark).ShouldNotContainSecrets(
            ("a name from the directory of the tracker", "Olena Kovalenko"),
            ("another name from the directory", "Taras Bondar"),
            ("the text of the search", "Olena"),
            ("an account id", "acc-1"),
            ("another account id", "acc-2"),
            ("the title of a forecast", PrivateTitle),
            ("an e-mail address", first.Email));

        // The audit log: the key and the project, nothing of the forecast, no name, no account.
        var rows = await _fixture.Factory.QueryAsync(db => db.Database.SqlQuery<AuditRow>(
                $"""
                SELECT action AS action, details::text AS details FROM planner.audit_log
                WHERE project_id = {w.ProjectId}
                  AND action IN ('prediction.linked', 'prediction.unlinked', 'tracker_link.confirmed', 'tracker_link.removed')
                """)
            .ToListAsync(Ct));

        rows.Count(row => row.Action == "prediction.linked").ShouldBe(2);
        rows.Count(row => row.Action == "prediction.unlinked").ShouldBe(1);
        rows.Count(row => row.Action == "tracker_link.confirmed").ShouldBe(3);
        rows.Count(row => row.Action == "tracker_link.removed").ShouldBe(1);
        foreach (var row in rows)
        {
            var details = row.Details ?? string.Empty;
            details.ShouldNotContain(PrivateTitle, customMessage: row.Action);
            details.ShouldNotContain("quokka", customMessage: row.Action);
            System.Text.RegularExpressions.Regex.IsMatch(details, @"\bacc-\d\b").ShouldBeFalse(row.Action);
            details.ShouldNotContain("@", customMessage: row.Action);
            foreach (var name in RosterNames)
            {
                details.ShouldNotContain(name, customMessage: row.Action);
            }
        }

        foreach (var row in rows.Where(row => row.Action == "prediction.linked"))
        {
            using var details = JsonDocument.Parse(row.Details!);
            details.RootElement.EnumerateObject().Select(property => property.Name).Order().ShouldBe(["issueKey", "resolved"]);
            details.RootElement.GetProperty("issueKey").GetString().ShouldStartWith("DEMO-");
        }

        foreach (var row in rows.Where(row => row.Action.StartsWith("tracker_link.", StringComparison.Ordinal)))
        {
            using var details = JsonDocument.Parse(row.Details!);
            details.RootElement.EnumerateObject().Select(property => property.Name)
                .ShouldAllBe(name => name == "projectId" || name == "byTeamLead", row.Action);
        }

        // The journal a team lead may read does not show any of it.
        var actions = new HashSet<string>();
        for (var page = 1; ; page++)
        {
            using var list = await (await w.SendAsync(w.Lead, HttpMethod.Get, $"/api/v1/projects/{w.ProjectId}/audit?pageSize=100&page={page}")).ExpectAsync(HttpStatusCode.OK);
            var items = list.RootElement.GetProperty("items").EnumerateArray().ToList();
            foreach (var item in items)
            {
                actions.Add(item.GetProperty("action").GetString()!);
            }

            if (items.Count < 100)
            {
                break;
            }
        }

        actions.ShouldNotBeEmpty();
        actions.ShouldAllBe(action => !action.StartsWith("prediction.", StringComparison.Ordinal)
                                      && !action.StartsWith("tracker_link.", StringComparison.Ordinal)
                                      && !action.StartsWith("analog.", StringComparison.Ordinal));
    }
}
