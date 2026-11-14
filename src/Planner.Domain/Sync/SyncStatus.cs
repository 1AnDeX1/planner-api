namespace Planner.Domain.Sync;

public enum SyncStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}
