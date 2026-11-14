namespace Planner.Application.Abstractions.Trackers.Models;

/// <summary>The normalized names of <see cref="TrackerChange.Field"/>.</summary>
public static class TrackerFields
{
    public const string Status = "status";
    public const string Assignee = "assignee";
    public const string StoryPoints = "storyPoints";
    public const string Summary = "summary";
    public const string Description = "description";
    public const string Labels = "labels";
    public const string Components = "components";
    public const string IssueType = "issueType";
    public const string Priority = "priority";
    public const string Resolution = "resolution";

    public static IReadOnlyList<string> All { get; } =
    [
        Status, Assignee, StoryPoints, Summary, Description, Labels, Components, IssueType, Priority, Resolution,
    ];
}
