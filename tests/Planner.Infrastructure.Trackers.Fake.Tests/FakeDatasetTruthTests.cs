using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// The "truth" of the generator against the real domain code: the timeline of every generated issue goes through
/// <see cref="TimelineBuilder"/> and <see cref="ActiveTimeCalculator"/> (default calendar, default roles), and the result must
/// be exactly the active time the generator promised. The generator's own <see cref="WorkClock"/> shares no code with the calculator.
/// </summary>
public class FakeDatasetTruthTests
{
    private static readonly Dictionary<string, StatusInfo> Statuses = new()
    {
        ["1"] = new(Guid.Parse("00000000-0000-0000-0000-000000000001"), StatusRole.NotCounted, TrackerCategory.ToDo),
        ["2"] = new(Guid.Parse("00000000-0000-0000-0000-000000000002"), StatusRole.InWork, TrackerCategory.InProgress),
        ["3"] = new(Guid.Parse("00000000-0000-0000-0000-000000000003"), StatusRole.Waiting, TrackerCategory.InProgress),
        ["4"] = new(Guid.Parse("00000000-0000-0000-0000-000000000004"), StatusRole.Waiting, TrackerCategory.InProgress),
        ["5"] = new(Guid.Parse("00000000-0000-0000-0000-000000000005"), StatusRole.Waiting, TrackerCategory.InProgress),
        ["6"] = new(Guid.Parse("00000000-0000-0000-0000-000000000006"), StatusRole.NotCounted, TrackerCategory.Done),
        ["7"] = new(Guid.Parse("00000000-0000-0000-0000-000000000007"), StatusRole.NotCounted, TrackerCategory.InProgress),
    };

    private static readonly IReadOnlyDictionary<Guid, StatusInfo> ById = Statuses.Values.ToDictionary(status => status.Id);

    private static Guid Person(string accountId) => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, byte.Parse(accountId[^1..], System.Globalization.CultureInfo.InvariantCulture));

    private static ActiveTimeResult Calculate(TrackerIssue issue, out IReadOnlyList<IntervalDraft> intervals)
    {
        var transitions = issue.Changes
            .Where(change => change.Field == TrackerFields.Status)
            .Select(change => new StatusTransition(change.At, Statuses[change.ToId!].Id))
            .ToArray();
        var assignees = issue.Changes
            .Where(change => change.Field == TrackerFields.Assignee)
            .Select(change => new AssigneeChange(change.At, change.ToId is null ? null : Person(change.ToId)))
            .ToArray();

        intervals = TimelineBuilder.Build(
            issue.CreatedAt,
            Statuses[issue.InitialStatus.ExternalId].Id,
            issue.InitialAssigneeId is null ? null : Person(issue.InitialAssigneeId),
            transitions,
            assignees);

        return ActiveTimeCalculator.Calculate(intervals, ById, WorkCalendar.Default);
    }

    public static TheoryData<string> ProjectKeys => ["DEMO", "SMALL"];

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void ActiveMinutes_OfEveryCompletedIssue_EqualTheTruth_WithNoExceptions(string key)
    {
        var mismatches = new List<string>();

        foreach (var (issue, truth) in DatasetAccess.Pairs(key).Where(pair => pair.Truth.Category != FakeIssueCategory.Open))
        {
            var result = Calculate(issue, out _);
            if (result.ActiveMinutes != truth.ActiveMinutes)
            {
                mismatches.Add($"{issue.Key}: calculator {result.ActiveMinutes}, truth {truth.ActiveMinutes} ({truth.Category})");
            }
        }

        mismatches.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void ReopenedFlag_OfEveryIssue_EqualsTheTruth(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            Calculate(issue, out _).Reopened.ShouldBe(truth.Reopened, issue.Key);
        }
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void Eligibility_OfEveryCompletedIssue_MatchesTheCategoryOfTheTruth(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key).Where(pair => pair.Truth.Category != FakeIssueCategory.Open))
        {
            var result = Calculate(issue, out _);
            var facts = new IssueFacts(issue.CompletedAt(), HasTimeline: true, result.ActiveMinutes, issue.Resolution, issue.SnapshotQuality);

            var (isEligible, reason) = EligibilityPolicy.Evaluate(facts, EligibilitySettings.Default);

            isEligible.ShouldBe(truth.Category == FakeIssueCategory.Eligible, issue.Key);
            reason.ShouldBe(
                truth.Category switch
                {
                    FakeIssueCategory.Eligible => null,
                    FakeIssueCategory.ExcludedResolution => IneligibleReason.ExcludedResolution,
                    FakeIssueCategory.BelowMinThreshold => IneligibleReason.BelowMinThreshold,
                    FakeIssueCategory.NoInWorkTime => IneligibleReason.NoInWorkTime,
                    FakeIssueCategory.SnapshotInconsistent => IneligibleReason.SnapshotInconsistent,
                    _ => throw new InvalidOperationException(),
                },
                issue.Key);
        }
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void OpenIssues_HaveNoClosedWorkYet_AndAreNotCompleted(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key).Where(pair => pair.Truth.Category == FakeIssueCategory.Open))
        {
            truth.ActiveMinutes.ShouldBe(0, issue.Key);
            Calculate(issue, out var intervals).ActiveMinutes.ShouldBe(0, issue.Key);
            intervals[^1].EndAt.ShouldBeNull(issue.Key);

            var facts = new IssueFacts(issue.CompletedAt(), HasTimeline: true, 0, issue.Resolution, issue.SnapshotQuality);
            EligibilityPolicy.Evaluate(facts, EligibilitySettings.Default).Reason.ShouldBe(IneligibleReason.NotCompleted, issue.Key);
        }
    }

    [Fact]
    public void Timelines_AreAcceptedByTheBuilder_WithoutEmptyOrOverlappingIntervals()
    {
        foreach (var issue in DatasetAccess.Project("DEMO").Issues)
        {
            Calculate(issue, out var intervals);

            intervals[0].StartAt.ShouldBe(issue.CreatedAt, issue.Key);
            for (var i = 0; i < intervals.Count - 1; i++)
            {
                intervals[i].EndAt.ShouldBe(intervals[i + 1].StartAt, issue.Key);
                intervals[i].EndAt!.Value.ShouldBeGreaterThan(intervals[i].StartAt, issue.Key);
            }
        }
    }

    [Fact]
    public void Episodes_SplitIssues_HaveTwoEpisodes()
    {
        var episodes = DatasetAccess.Project("DEMO").Issues
            .Where(issue => issue.CurrentStatusCategory == TrackerCategory.Done)
            .Select(issue => Calculate(issue, out _).Episodes)
            .ToArray();

        // A quarter of the issues is split by "Blocked"; reopened issues add one more episode.
        episodes.Count(count => count >= 2).ShouldBeInRange(120, 260);
        episodes.ShouldAllBe(count => count <= 3);
    }
}
