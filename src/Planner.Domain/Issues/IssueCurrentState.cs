namespace Planner.Domain.Issues;

/// <summary>
/// The "current" fields of an issue as the tracker reports them now (what is shown, not what similarity is computed from).
/// <paramref name="Description"/> is plain text; <paramref name="Components"/> and <paramref name="Labels"/> are kept as written.
/// <paramref name="IsDone"/> is the tracker's own "done" category; <paramref name="CompletedAt"/> the completion date the tracker gave
/// (never the time of the last update), and <paramref name="CompletionBeforeCreated"/> says that the tracker gave one earlier than the creation.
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
    bool IsDone,
    DateTimeOffset? CompletedAt,
    bool CompletionBeforeCreated,
    string? Resolution,
    int? OriginalEstimateMinutes,
    decimal? StoryPoints,
    int? TimeSpentMinutes,
    Guid? PrimaryPersonId,
    SnapshotQuality SnapshotQuality,
    DateTimeOffset ExternalUpdatedAt,
    string Url);
