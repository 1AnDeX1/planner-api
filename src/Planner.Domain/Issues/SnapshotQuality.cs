namespace Planner.Domain.Issues;

/// <summary>How trustworthy the reconstruction of an issue's "at creation" state is.</summary>
public enum SnapshotQuality
{
    /// <summary>Taken from the change history without gaps.</summary>
    Reliable,

    /// <summary>Partly reconstructed from the current state.</summary>
    Reconstructed,

    /// <summary>The history contradicts itself; the issue is not used as an analog.</summary>
    Inconsistent,

    Unknown,
}
