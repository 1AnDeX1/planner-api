namespace Planner.Domain.Issues;

/// <summary>Why a stored issue may not serve as an analog; the database spelling is the snake_case name.</summary>
public enum IneligibleReason
{
    NotCompleted,
    NoHistory,
    NoInWorkTime,
    BelowMinThreshold,
    ExcludedResolution,
    SnapshotInconsistent,
}
