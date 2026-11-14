namespace Planner.Domain.Issues;

/// <summary>
/// The "current" fields of an issue as the tracker reports them now (what is shown, not what similarity is computed from).
/// <paramref name="Description"/> is plain text; <paramref name="Components"/> and <paramref name="Labels"/> are kept as written.
/// </summary>
public sealed record IssueCurrentState(
    string ExternalId,
    string Key,
    string IssueType,
    string? Priority,
    string? ParentKey,
    string Summary,
    string Description,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    DateTimeOffset CreatedAt,
    string? Resolution,
    int? OriginalEstimateMinutes,
    decimal? StoryPoints,
    int? TimeSpentMinutes,
    Guid? FinalStatusId,
    SnapshotQuality SnapshotQuality,
    DateTimeOffset ExternalUpdatedAt,
    string Url);
