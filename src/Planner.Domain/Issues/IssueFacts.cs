namespace Planner.Domain.Issues;

/// <summary>What <see cref="EligibilityPolicy"/> looks at.</summary>
public sealed record IssueFacts(
    DateTimeOffset? CompletedAt,
    bool HasTimeline,
    int ActiveMinutes,
    string? Resolution,
    SnapshotQuality SnapshotQuality);
