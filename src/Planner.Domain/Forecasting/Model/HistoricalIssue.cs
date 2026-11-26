using Planner.Domain.Issues;

namespace Planner.Domain.Forecasting.Model;

/// <summary>
/// A completed issue of the history, as the snapshot of its features saw it at creation (never its current fields).
/// <see cref="Tokens"/> are the words of the summary and the description with their repeats (term frequencies need them);
/// <see cref="Concepts"/> are the normalized concepts Claude extracted, or null while there are none.
/// </summary>
public sealed record HistoricalIssue(
    Guid Id,
    string Key,
    string? IssueType,
    IReadOnlySet<string> Labels,
    IReadOnlySet<string> Components,
    IReadOnlyList<string> Tokens,
    IReadOnlyList<string>? Concepts,
    DateTimeOffset CompletedAt,
    int TargetMinutes,
    int? OriginalEstimateMinutes,
    TargetSource TargetSource = TargetSource.Worklog);
