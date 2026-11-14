namespace Planner.Domain.Forecasting.Model;

/// <summary>
/// A completed issue of the history, as the snapshot of its features saw it at creation (never its current fields).
/// <see cref="Tokens"/> are distinct.
/// </summary>
public sealed record HistoricalIssue(
    Guid Id,
    string Key,
    string? IssueType,
    IReadOnlySet<string> Labels,
    IReadOnlySet<string> Components,
    int? Complexity,
    IReadOnlySet<string> Tokens,
    DateTimeOffset CompletedAt,
    int ActiveMinutes,
    int? OriginalEstimateMinutes);
