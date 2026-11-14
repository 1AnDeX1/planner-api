using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// What the active time of a generated issue must be under given roles and a given calendar, worked out in the test straight from the
/// tracker's history by the domain calculator, independently of the import (which stores the intervals and recomputes from them).
/// </summary>
internal static class ActiveTimeOracle
{
    /// <summary>The roles the system suggests for the demo workflow, confirmed: only "In Progress" counts.</summary>
    public static StatusRole DefaultRole(string externalStatusId) => externalStatusId switch
    {
        "2" => StatusRole.InWork,
        "3" or "4" or "5" => StatusRole.Waiting,
        _ => StatusRole.NotCounted,
    };

    public static int ActiveMinutes(TrackerIssue issue, Func<string, StatusRole> roleOf, WorkCalendar calendar)
    {
        var statuses = new Dictionary<string, StatusInfo>();
        StatusInfo Info(string externalId)
        {
            if (!statuses.TryGetValue(externalId, out var info))
            {
                var category = externalId switch { "1" => TrackerCategory.ToDo, "6" => TrackerCategory.Done, _ => TrackerCategory.InProgress };
                info = new StatusInfo(StatusGuid(externalId), roleOf(externalId), category);
                statuses[externalId] = info;
            }

            return info;
        }

        var transitions = issue.Changes
            .Where(change => change.Field == TrackerFields.Status)
            .Select(change => new StatusTransition(change.At, Info(change.ToId!).Id))
            .ToArray();
        var assignees = issue.Changes
            .Where(change => change.Field == TrackerFields.Assignee)
            .Select(change => new AssigneeChange(change.At, change.ToId is null ? null : PersonGuid(change.ToId)))
            .ToArray();

        var intervals = TimelineBuilder.Build(
            issue.CreatedAt,
            Info(issue.InitialStatus.ExternalId).Id,
            issue.InitialAssigneeId is null ? null : PersonGuid(issue.InitialAssigneeId),
            transitions,
            assignees);

        return ActiveTimeCalculator.Calculate(intervals, statuses.Values.ToDictionary(status => status.Id), calendar).ActiveMinutes;
    }

    public static (bool IsEligible, IneligibleReason? Reason) Eligibility(TrackerIssue issue, int activeMinutes)
        => EligibilityPolicy.Evaluate(
            new IssueFacts(CompletedAt(issue), HasTimeline: true, activeMinutes, issue.Resolution, issue.SnapshotQuality),
            EligibilitySettings.Default);

    /// <summary>The moment of the last move to Done when the issue ends in Done; null otherwise.</summary>
    public static DateTimeOffset? CompletedAt(TrackerIssue issue)
        => issue.CurrentStatusCategory == TrackerCategory.Done
            ? issue.Changes.Where(change => change.Field == TrackerFields.Status && change.ToId == "6").Select(change => (DateTimeOffset?)change.At).LastOrDefault()
            : null;

    private static Guid StatusGuid(string externalId) => new(int.Parse(externalId, System.Globalization.CultureInfo.InvariantCulture), 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);

    private static Guid PersonGuid(string accountId) => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)accountId.GetHashCode(StringComparison.Ordinal));
}
