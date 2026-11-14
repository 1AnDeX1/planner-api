using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// The recurring job (<c>Sync:IncrementalCron</c>): queues an incremental run, requested by nobody, for every project that has had a
/// full import and has no active run. Switching <c>Sync:IncrementalEnabled</c> off makes an already registered job do nothing.
/// </summary>
public sealed class IncrementalSyncJob(
    AppDbContext db,
    ISyncRunRepository runs,
    IUnitOfWork unitOfWork,
    SyncRunDispatcher dispatcher,
    IOptions<SyncOptions> options,
    TimeProvider timeProvider)
{
    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        if (!options.Value.IncrementalEnabled)
        {
            return;
        }

        var projectIds = await db.Projects.AsNoTracking()
            .Where(project => project.LastFullSyncAt != null && project.ArchivedAt == null)
            .Select(project => project.Id)
            .ToListAsync(ct);

        foreach (var projectId in projectIds)
        {
            if (await runs.HasActiveAsync(projectId, ct))
            {
                continue;
            }

            // Losing the race for the single active slot is a failed result, and "somebody else is already syncing" is fine.
            await unitOfWork.ExecuteAsync(
                _ =>
                {
                    var run = SyncRun.Queue(projectId, SyncKind.Incremental, requestedByUserId: null, timeProvider.GetUtcNow());
                    runs.Add(run);
                    unitOfWork.OnCommitted(token => dispatcher.DispatchAsync(run.Id, token));
                    return Task.FromResult(Result.Success(Unit.Value));
                },
                ct);
        }
    }
}
