using Hangfire;
using Planner.Application.Features.Sync;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// The background job of a sync run. A failure is recorded in the run itself (the single source of truth about its state), so Hangfire
/// does not retry: repeating a run is a decision of the user. A run that already ended is left alone, which makes a duplicate
/// delivery of the job harmless; a run that is queued or running (the process died) is executed again, the import being an upsert.
/// </summary>
public sealed class SyncJob
{
    private readonly RunSyncHandler _handler;

    public SyncJob(RunSyncHandler handler)
    {
        _handler = handler;
    }

    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(Guid syncRunId, CancellationToken ct) => _handler.RunAsync(syncRunId, ct);
}
