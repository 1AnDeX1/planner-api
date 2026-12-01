namespace Planner.Application.Abstractions.Trackers.Models;

/// <summary>Which open issues of a project to look at (plan 17).</summary>
public enum BacklogScope
{
    /// <summary>Every issue that is not done.</summary>
    Backlog,

    /// <summary>The open issues of the sprints that run now; a subset of <see cref="Backlog"/>.</summary>
    ActiveSprint,
}

/// <summary>A search of the open issues of one project. <paramref name="Text"/> is plain text to look for in the titles, never a query language.</summary>
public sealed record BacklogQuery(BacklogScope Scope, string? Text, int Offset, int Limit)
{
    // The text a user typed stays out of every log line that prints the query.
    public override string ToString() => $"{nameof(BacklogQuery)} {{ Scope = {Scope}, Offset = {Offset}, Limit = {Limit} }}";
}

/// <summary>
/// An open issue as the tracker shows it now. Nothing about people. <paramref name="Position"/> is the place (from 1) in the order of the
/// backlog within the result of the query.
/// </summary>
public sealed record TrackerBacklogIssue(
    string Key,
    string Summary,
    string DescriptionPlain,
    string IssueType,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? OriginalEstimateMinutes,
    string Status,
    string? SprintName,
    int Position);

public sealed record TrackerBacklogPage(IReadOnlyList<TrackerBacklogIssue> Issues, bool HasMore);
