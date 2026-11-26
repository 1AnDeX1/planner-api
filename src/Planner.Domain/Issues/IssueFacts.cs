namespace Planner.Domain.Issues;

/// <summary>What <see cref="EligibilityPolicy"/> looks at.</summary>
public sealed record IssueFacts(
    bool IsDone,
    DateTimeOffset? CompletedAt,
    int? TargetMinutes,
    string? Resolution,
    SnapshotQuality SnapshotQuality);
