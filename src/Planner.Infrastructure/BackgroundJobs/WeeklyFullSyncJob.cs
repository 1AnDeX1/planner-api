using Hangfire;
using Planner.Application.Features.Sync;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// The recurring job <c>sync-full-weekly</c>: every quarter of an hour of Sunday night it queues a full run for the scheduled projects
/// whose slot has come (<see cref="ScheduledSyncStarter"/>), so that reopened and deleted issues are found. Switching
/// <c>Sync:IncrementalEnabled</c> off makes an already registered job do nothing.
/// </summary>
public sealed class WeeklyFullSyncJob
{
    private readonly ScheduledSyncStarter _starter;

    public WeeklyFullSyncJob(ScheduledSyncStarter starter)
    {
        _starter = starter;
    }

    [AutomaticRetry(Attempts = 0)]
    public Task RunAsync(CancellationToken ct) => _starter.StartDueFullAsync(ct);
}
