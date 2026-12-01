using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Mapping;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// Plan 13 (ADR 0014): what Jira gives about completion and time. Done is the status category; the completion date is the resolution date,
/// else the date the category changed, never the last update; the time is the total logged and the estimate, seconds turned into minutes.
/// The formats are not verified on a live Jira (docs/jira-smoke.md).
/// </summary>
[Trait("UC", "UC-01")]
public class CompletionAndTimeTests
{
    private static readonly StoryPointsField Points = new("customfield_10016", "Story point estimate");

    private static readonly DateTimeOffset Created = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private static TrackerIssue Map(string extraJson, string statusCategory = "done", params JiraChangeHistory[] histories)
    {
        var issue = B.Issue(statusCategory: statusCategory, extra: JsonNode.Parse(extraJson));
        var changelog = JiraChangelogNormalizer.Normalize(histories, new NormalizationContext(Points, []));
        return JiraIssueMapper.Map(issue, changelog, Points, new HashSet<string>())!;
    }

    [Fact]
    public void Done_WithAResolutionDate_IsCompletedThen()
    {
        var issue = Map("""{"resolutiondate":"2026-03-05T10:00:00.000+0000","statuscategorychangedate":"2026-03-06T10:00:00.000+0000"}""");

        issue.IsDone.ShouldBeTrue();
        issue.CompletedAt.ShouldBe(new DateTimeOffset(2026, 3, 5, 10, 0, 0, TimeSpan.Zero));
        issue.CompletionBeforeCreated.ShouldBeFalse();
    }

    [Fact]
    public void Done_WithoutAResolutionDate_TakesTheDateTheCategoryChanged()
    {
        var issue = Map("""{"resolutiondate":null,"statuscategorychangedate":"2026-03-06T10:00:00.000+0000"}""");

        issue.CompletedAt.ShouldBe(new DateTimeOffset(2026, 3, 6, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Done_WithNeitherDate_HasNoCompletionDate_AndTheLastUpdateIsNeverUsed()
    {
        // B.Issue is updated on 2026-03-09: that moment must not become the completion.
        var issue = Map("{}");

        issue.IsDone.ShouldBeTrue();
        issue.CompletedAt.ShouldBeNull();
        issue.CompletionBeforeCreated.ShouldBeFalse();
        issue.UpdatedAt.ShouldBe(new DateTimeOffset(2026, 3, 9, 8, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void ADateEarlierThanTheCreation_IsNotBelieved_AndTheNextOneIsTried()
    {
        var issue = Map("""{"resolutiondate":"2026-02-01T10:00:00.000+0000","statuscategorychangedate":"2026-03-06T10:00:00.000+0000"}""");

        issue.CompletedAt.ShouldBe(new DateTimeOffset(2026, 3, 6, 10, 0, 0, TimeSpan.Zero));
        issue.CompletionBeforeCreated.ShouldBeFalse();
    }

    [Fact]
    public void OnlyDatesEarlierThanTheCreation_GiveNoDate_AndSaySo()
    {
        var issue = Map("""{"resolutiondate":"2026-02-01T10:00:00.000+0000","statuscategorychangedate":"2026-02-02T10:00:00.000+0000"}""");

        issue.CompletedAt.ShouldBeNull();
        issue.CompletionBeforeCreated.ShouldBeTrue();
        issue.CreatedAt.ShouldBe(Created);
    }

    [Theory]
    [InlineData("new")]
    [InlineData("indeterminate")]
    [InlineData("undefined")]
    public void NotDone_HasNoCompletionDate_WhateverDatesJiraSends(string category)
    {
        var issue = Map("""{"resolutiondate":"2026-03-05T10:00:00.000+0000","statuscategorychangedate":"2026-03-06T10:00:00.000+0000"}""", category);

        issue.IsDone.ShouldBeFalse();
        issue.CompletedAt.ShouldBeNull();
        issue.CompletionBeforeCreated.ShouldBeFalse();
    }

    [Theory]
    [InlineData(29, 0)]
    [InlineData(30, 1)]
    [InlineData(59, 1)]
    [InlineData(89, 1)]
    [InlineData(90, 2)]
    [InlineData(4500, 75)]
    public void Seconds_BecomeMinutes_HalfAwayFromZero(int seconds, int minutes)
    {
        var issue = Map($$"""{"timespent":{{seconds}},"timeoriginalestimate":{{seconds}}}""");

        issue.TimeSpentMinutes.ShouldBe(minutes);
        issue.OriginalEstimateMinutes.ShouldBe(minutes);
    }

    [Fact]
    public void WithoutTimeTracking_BothTimesAreNull()
    {
        var absent = Map("{}");
        var nulls = Map("""{"timespent":null,"timeoriginalestimate":null}""");

        (absent.TimeSpentMinutes, absent.OriginalEstimateMinutes).ShouldBe(((int?)null, (int?)null));
        (nulls.TimeSpentMinutes, nulls.OriginalEstimateMinutes).ShouldBe(((int?)null, (int?)null));
    }

    [Fact]
    public void AnUnreadableHistory_GivesNoStoryPointsAtCreation_NotTheCurrentOnes()
    {
        var issue = Map(
            """{"customfield_10016": 8}""",
            "done",
            new JiraChangeHistory("1", null, B.Text("garbage"), [B.Summary("a", "b")]));

        issue.StoryPoints.ShouldBe(8m);
        issue.InitialStoryPoints.ShouldBeNull();
    }
}
