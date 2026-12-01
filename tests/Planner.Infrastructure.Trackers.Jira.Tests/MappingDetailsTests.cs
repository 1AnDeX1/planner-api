using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Mapping;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

public class MappingDetailsTests
{
    // ---- Story Points field

    private static JiraFieldDefinition Field(string id, string name, string? type = "number") => new(id, name, type is null ? null : new JiraFieldSchema(type));

    private static (StoryPointsField? Field, IReadOnlyList<string> Logs) Resolve(string? configured, params JiraFieldDefinition[] fields)
    {
        var logs = new CapturingLoggerProvider();
        var result = JiraFieldResolver.Resolve(fields, configured, logs.CreateLogger("test"));
        return (result.Count == 0 ? null : result[0], logs.Records);
    }

    [Fact]
    public void StoryPoints_EstimateIsPreferredToStoryPoints()
        => Resolve(null, Field("customfield_10040", "Story Points"), Field("customfield_10016", "Story point estimate"))
            .Field.ShouldBe(new StoryPointsField("customfield_10016", "Story point estimate"));

    [Fact]
    public void StoryPoints_WithoutAnEstimate_TheOldNameIsUsed()
        => Resolve(null, Field("customfield_10040", "story points")).Field.ShouldBe(new StoryPointsField("customfield_10040", "story points"));

    [Fact]
    public void StoryPoints_SeveralOfOneName_TheSmallestIdWins_WithAWarningThatNamesOnlyTheField()
    {
        var (field, logs) = Resolve(null, Field("customfield_10100", "Story point estimate"), Field("customfield_10016", "Story point estimate"), Field("customfield_10020", "Story point estimate"));

        field!.Id.ShouldBe("customfield_10016");
        logs.ShouldContain(record => record.Contains("jira.story_points_ambiguous", StringComparison.Ordinal) && record.Contains("Story point estimate", StringComparison.Ordinal));
    }

    [Fact]
    public void StoryPoints_AFieldThatIsNotANumber_IsNotACandidate()
        => Resolve(null, Field("customfield_10016", "Story point estimate", "string"), Field("customfield_10017", "Story Points", null)).Field.ShouldBeNull();

    [Fact]
    public void StoryPoints_NoCandidate_IsNull() => Resolve(null, Field("summary", "Summary", "string")).Field.ShouldBeNull();

    [Fact]
    public void StoryPoints_TheConfiguredId_OverridesTheSearch()
        => Resolve("customfield_99999", Field("customfield_10016", "Story point estimate")).Field.ShouldBe(new StoryPointsField("customfield_99999", null));

    // ---- Bots

    [Fact]
    public void Bots_AreTheAppAuthors_AndAssigneesThatAreAppsElsewhereInTheRequest()
    {
        var changelog = JiraChangelogNormalizer.Normalize(
            [
                B.HistoryBy("1", "2026-03-01T09:00:00.000+0000", "bot-1", "app", B.Status("1", "To Do", "2", "In Progress")),
                B.HistoryBy("2", "2026-03-01T10:00:00.000+0000", "acc-2", "atlassian", B.Item("assignee", "assignee", "acc-2", null, "bot-2", null)),
                B.HistoryBy("3", "2026-03-01T11:00:00.000+0000", "acc-2", "atlassian", B.Item("assignee", "assignee", "bot-2", null, "acc-3", null)),
            ],
            new NormalizationContext(null, []));

        BotDetector.Detect(changelog, new HashSet<string> { "bot-1", "bot-2", "bot-9" }).ShouldBe(["bot-1", "bot-2"]);
        BotDetector.Detect(changelog, new HashSet<string> { "bot-1" }).ShouldBe(["bot-1"]);
    }

    [Fact]
    public void Bots_APersonIsNeverOne()
    {
        var changelog = JiraChangelogNormalizer.Normalize(
            [B.HistoryBy("1", "2026-03-01T09:00:00.000+0000", "acc-1", "atlassian", B.Status("1", "To Do", "2", "In Progress"))],
            new NormalizationContext(null, []));

        BotDetector.Detect(changelog, new HashSet<string>()).ShouldBeEmpty();
    }

    // ---- JQL

    [Fact]
    public void Jql_IsBoundedByTheProject_AndOrdered()
        => JiraJql.CompletedIssues("DEMO", null, null).ShouldBe("project = \"DEMO\" AND statusCategory = Done ORDER BY updated ASC, key ASC");

    [Fact]
    public void Jql_QuotesAndBackslashesOfTheKey_AreEscaped()
        => JiraJql.CompletedIssues("A\"B\\C", null, null).ShouldStartWith("project = \"A\\\"B\\\\C\" AND");

    [Fact]
    public void Jql_UpdatedSince_IsWrittenInTheZoneOfTheUser_OneMinuteEarlier_ToTheMinute()
    {
        // 12:34:56 UTC on 2026-03-10; New York is on daylight time then (UTC-4): 08:34:56, minus a minute, cut to the minute -> 08:33.
        var jql = JiraJql.CompletedIssues("DEMO", new DateTimeOffset(2026, 3, 10, 12, 34, 56, TimeSpan.Zero), "America/New_York");

        jql.ShouldContain("AND updated >= \"2026-03-10 08:33\"");
    }

    [Fact]
    public void Jql_UpdatedSince_GivenInAnotherOffset_MeansTheSameInstant()
    {
        var jql = JiraJql.CompletedIssues("DEMO", new DateTimeOffset(2026, 3, 10, 14, 34, 56, TimeSpan.FromHours(2)), "America/New_York");

        jql.ShouldContain("AND updated >= \"2026-03-10 08:33\"");
    }

    [Fact]
    public void Jql_UpdatedSince_AcrossMidnightAndYearEnd_StaysCorrect()
        => JiraJql.CompletedIssues("DEMO", new DateTimeOffset(2026, 1, 1, 0, 0, 30, TimeSpan.Zero), "UTC").ShouldContain("updated >= \"2025-12-31 23:59\"");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Not/A_Zone")]
    public void Jql_UnknownZone_StartsHalfADayEarlier_BecauseTooManyIssuesAreHarmless_TooFewAreNot(string? zone)
        => JiraJql.CompletedIssues("DEMO", new DateTimeOffset(2026, 3, 10, 12, 34, 56, TimeSpan.Zero), zone).ShouldContain("updated >= \"2026-03-10 00:33\"");

    // ---- Moments

    [Theory]
    [InlineData("2026-03-01T10:15:30.000+0200", "2026-03-01T08:15:30Z")]
    [InlineData("2026-03-01T10:15:30.123-0530", "2026-03-01T15:45:30.123Z")]
    [InlineData("2026-03-01T10:15:30.000+00:00", "2026-03-01T10:15:30Z")]
    [InlineData("2026-03-01T10:15:30Z", "2026-03-01T10:15:30Z")]
    [InlineData("1772356530000", "2026-03-01T09:15:30Z")]
    public void Time_IsParsedInEveryFormOfJira_ToUtc(string text, string expectedUtc)
        => JiraTime.Parse(text).ShouldBe(DateTimeOffset.Parse(expectedUtc, System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    [InlineData("2026-13-45T00:00:00.000+0000")]
    public void Time_ThatIsNotAMoment_IsNull(string? text) => JiraTime.Parse(text).ShouldBeNull();

    // ---- Errors and the pause between attempts

    private static Error Map(HttpStatusCode status, string? loginReason = null)
    {
        using var response = new HttpResponseMessage(status);
        if (loginReason is not null)
        {
            response.Headers.Add("X-Seraph-LoginReason", loginReason);
        }

        return JiraErrorMapper.Map(response.StatusCode, response.Headers);
    }

    [Theory]
    [InlineData(401, "tracker.credentials_rejected")]
    [InlineData(403, "tracker.permission_denied")]
    [InlineData(404, "tracker.not_found")]
    [InlineData(429, "tracker.rate_limited")]
    [InlineData(408, "tracker.unavailable")]
    [InlineData(500, "tracker.unavailable")]
    [InlineData(503, "tracker.unavailable")]
    [InlineData(504, "tracker.unavailable")]
    [InlineData(400, "tracker.bad_response")]
    [InlineData(410, "tracker.bad_response")]
    public void Status_IsMappedToTheAgreedCode(int status, string code) => Map((HttpStatusCode)status).Code.ShouldBe(code);

    [Fact]
    public void Forbidden_AfterFailedLogins_IsRejectedCredentials()
        => Map(HttpStatusCode.Forbidden, "AUTHENTICATION_DENIED").Code.ShouldBe("tracker.credentials_rejected");

    [Fact]
    public void Forbidden_WithAnotherLoginReason_IsAMissingPermission()
        => Map(HttpStatusCode.Forbidden, "OK").Code.ShouldBe("tracker.permission_denied");

    [Fact]
    public void RetryAfter_InSecondsAndAsADate_IsHonoured_AndCapped()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero));

        TimeSpan? After(Action<HttpResponseMessage> set)
        {
            using var response = new HttpResponseMessage((HttpStatusCode)429);
            set(response);
            return JiraTrackerServiceCollectionExtensions.RetryAfter(response, time);
        }

        After(response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(3))).ShouldBe(TimeSpan.FromSeconds(3));
        After(response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(time.GetUtcNow().AddSeconds(7))).ShouldBe(TimeSpan.FromSeconds(7));
        After(response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(time.GetUtcNow().AddSeconds(-7))).ShouldBe(TimeSpan.Zero);
        After(response => response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1))).ShouldBe(TimeSpan.FromSeconds(60));
        After(_ => { }).ShouldBeNull();
    }

    // ---- The people of a credential

    [Fact]
    public void BasicAuth_IsBase64OfEmailColonToken_AndNothingForOtherCredentials()
    {
        var provider = new BasicAuthProvider();

        var header = provider.CreateHeader(new ConnectionInfo(Planner.Domain.Integrations.TrackerType.Jira, "https://x.atlassian.net", null, new ApiTokenCredentials("me@example.com", "t0k3n")));

        header!.Scheme.ShouldBe("Basic");
        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter!)).ShouldBe("me@example.com:t0k3n");
        provider.CreateHeader(new ConnectionInfo(Planner.Domain.Integrations.TrackerType.Jira, "https://x.atlassian.net", null, new NoCredentials())).ShouldBeNull();
        provider.CreateHeader(new ConnectionInfo(Planner.Domain.Integrations.TrackerType.Jira, "https://x.atlassian.net", null, new ApiTokenCredentials("me@example.com", ""))).ShouldBeNull();
    }

    [Fact]
    public void Options_OutsideTheirLimits_AreRejected()
    {
        var validator = new JiraOptionsValidator();

        validator.Validate(null, new JiraOptions()).Succeeded.ShouldBeTrue();
        validator.Validate(null, new JiraOptions { IssueBatchSize = 101 }).Failed.ShouldBeTrue();
        validator.Validate(null, new JiraOptions { IssueBatchSize = 0 }).Failed.ShouldBeTrue();
        validator.Validate(null, new JiraOptions { MaxConcurrentRequests = 0 }).Failed.ShouldBeTrue();
        validator.Validate(null, new JiraOptions { RequestTimeoutSeconds = 0 }).Failed.ShouldBeTrue();
    }

    [Fact]
    public void ChangelogFieldIds_AreSevenWithStoryPoints_SixWithout_AndNeverStatusPriorityOrResolution()
    {
        JiraFieldMap.ChangelogFieldIds([new StoryPointsField("customfield_10016", null)]).Count.ShouldBe(7);
        JiraFieldMap.ChangelogFieldIds([new StoryPointsField("customfield_10016", null)]).Count.ShouldBeLessThanOrEqualTo(JiraFieldMap.MaxChangelogFieldIds);
        JiraFieldMap.ChangelogFieldIds([]).ShouldNotContain("status");
        JiraFieldMap.ChangelogFieldIds([]).ShouldNotContain("priority");
        JiraFieldMap.ChangelogFieldIds([]).ShouldNotContain("resolution");
        JiraFieldMap.ChangelogFieldIds([]).Count.ShouldBe(6);
        JiraFieldMap.IssueFields([]).Intersect(["creator", "reporter"]).ShouldBeEmpty("only the assignee is asked for of the people fields");
        JiraFieldMap.IssueFields([]).ShouldContain("assignee");
    }
}
