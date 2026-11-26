using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Sync;

namespace Planner.Infrastructure.Persistence.Queries;

public sealed class SyncRunQueries : ISyncRunQueries
{
    private readonly AppDbContext _db;

    public SyncRunQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<SyncRunDto>> ListAsync(Guid projectId, int page, int pageSize, CancellationToken ct)
    {
        var runs = _db.SyncRuns.AsNoTracking().Where(run => run.ProjectId == projectId);
        var total = await runs.CountAsync(ct);

        // PostgreSQL puts NULLs first in a descending order: a run that has not started yet comes first, as the plan wants.
        var rows = await runs
            .OrderByDescending(run => run.StartedAt)
            .ThenByDescending(run => run.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(run => new
            {
                run.Id,
                run.Kind,
                run.Status,
                run.StartedAt,
                run.FinishedAt,
                run.FetchedCount,
                run.UpsertedCount,
                run.EligibleCount,
                run.IneligibleCount,
                run.Error,
                run.RequestedByUserId,
            })
            .ToListAsync(ct);

        var items = rows
            .Select(row => new SyncRunDto(
                row.Id,
                row.Kind,
                row.Status,
                row.StartedAt,
                row.FinishedAt,
                row.FetchedCount,
                row.UpsertedCount,
                row.EligibleCount,
                row.IneligibleCount,
                row.Error?.Split(':', 2)[0],
                row.RequestedByUserId is null ? SyncRequester.Schedule : SyncRequester.User))
            .ToArray();

        return new PagedResult<SyncRunDto>(items, page, pageSize, total);
    }
}
