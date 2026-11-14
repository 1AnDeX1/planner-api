namespace Planner.Domain.Sync;

/// <summary>What a run does. <see cref="Recompute"/> never asks the tracker.</summary>
public enum SyncKind
{
    Full,
    Incremental,
    Recompute,
}
