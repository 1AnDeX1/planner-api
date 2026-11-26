using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Sync;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class SyncRunRepository : ISyncRunRepository
{
    private readonly AppDbContext _db;

    public SyncRunRepository(AppDbContext db)
    {
        _db = db;
    }

    public Task<SyncRun?> GetAsync(Guid id, CancellationToken ct)
        => _db.SyncRuns.FirstOrDefaultAsync(run => run.Id == id, ct);

    public Task<bool> HasActiveAsync(Guid projectId, CancellationToken ct)
        => _db.SyncRuns.AsNoTracking().AnyAsync(
            run => run.ProjectId == projectId && (run.Status == SyncStatus.Queued || run.Status == SyncStatus.Running),
            ct);

    public async Task<int> FailStaleAsync(Guid projectId, DateTimeOffset olderThan, DateTimeOffset now, CancellationToken ct)
    {
        var stale = await _db.SyncRuns
            .Where(run => run.ProjectId == projectId
                          && (run.Status == SyncStatus.Queued || run.Status == SyncStatus.Running)
                          && (run.StartedAt ?? run.CreatedAt) < olderThan)
            .ToListAsync(ct);

        foreach (var run in stale)
        {
            run.Fail(now, "stale", "the run did not finish in time");
        }

        // The failed runs are saved with the transaction of the caller, together with the run it queues right after.
        // The tracked changes are flushed first so that the one-active-run index sees them.
        if (stale.Count > 0)
        {
            await _db.SaveChangesAsync(ct);
        }

        return stale.Count;
    }

    public void Add(SyncRun run) => _db.SyncRuns.Add(run);
}
