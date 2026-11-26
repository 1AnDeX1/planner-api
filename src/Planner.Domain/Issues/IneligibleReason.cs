namespace Planner.Domain.Issues;

/// <summary>Why a stored issue may not serve as an analog; the database spelling is the snake_case name.</summary>
public enum IneligibleReason
{
    /// <summary>The tracker does not report the issue as done (or it was reopened).</summary>
    NotCompleted,

    /// <summary>The issue is done but the tracker gave no usable completion date.</summary>
    NoCompletedAt,

    /// <summary>Neither logged time nor an original estimate above zero.</summary>
    NoTarget,

    BelowMinThreshold,
    ExcludedResolution,
    SnapshotInconsistent,
}
