using Hangfire;
using Planner.Application.Features.Sync;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// The recurring job <c>sync-incremental</c> (<c>Sync:IncrementalCron</c>): queues an incremental run for every scheduled project that is
/// due (<see cref="ScheduledSyncStarter"/>). Switching <c>Sync:IncrementalEnabled</c> off makes an already registered job do nothing.
/// </summary>
public sealed class IncrementalSyncJob
{
    private readonly ScheduledSyncStarter _starter;

    public IncrementalSyncJob(ScheduledSyncStarter starter)
    {
        _starter = starter;
    }

    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(CancellationToken ct) => _starter.StartDueIncrementalAsync(ct);
}
