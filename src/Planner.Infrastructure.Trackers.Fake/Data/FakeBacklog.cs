using Planner.Application.Abstractions.Trackers.Models;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// The backlog of a demo project (plan 17), a layer of its own over the generated issues so that those stay as they were: further open issues
/// that exist only here, the order of the open issues and the running sprint.
/// </summary>
/// <param name="ExtraIssues">Open issues that are not among the generated ones. They are never completed, so the import never sees them.</param>
/// <param name="Ranking">Keys in the order of the backlog; an open issue that is not named comes after them, by its number.</param>
/// <param name="SprintName">The name of the running sprint; <c>null</c> for a project without sprints.</param>
/// <param name="SprintKeys">The keys of the issues of the running sprint.</param>
public sealed record FakeBacklog(
    IReadOnlyList<TrackerIssue> ExtraIssues,
    IReadOnlyList<string> Ranking,
    string? SprintName,
    IReadOnlySet<string> SprintKeys)
{
    public const string ToDoStatus = "To Do";
    public const string InProgressStatus = "In Progress";

    /// <summary>No further issues, no order of its own and no sprints.</summary>
    public static FakeBacklog None { get; } = new([], [], null, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>The demo tracker follows no statuses: an open issue that somebody was given is "in progress".</summary>
    public static string StatusOf(TrackerIssue issue)
        => issue.Changes.Any(change => change.Field == TrackerFields.Assignee) ? InProgressStatus : ToDoStatus;
}
