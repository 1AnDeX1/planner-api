namespace Planner.Application.Abstractions.Trackers.Models;

/// <summary>The normalized names of <see cref="TrackerChange.Field"/>: the fields whose history Planner follows.</summary>
public static class TrackerFields
{
    public const string Assignee = "assignee";
    public const string StoryPoints = "storyPoints";
    public const string Summary = "summary";
    public const string Description = "description";
    public const string Labels = "labels";
    public const string Components = "components";
    public const string IssueType = "issueType";

    public static IReadOnlyList<string> All { get; } =
    [
        Assignee, StoryPoints, Summary, Description, Labels, Components, IssueType,
    ];
}
