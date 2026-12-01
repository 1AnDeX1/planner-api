using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Infrastructure.Persistence.Queries;

public sealed class SyncScheduleQueries : ISyncScheduleQueries
{
    private readonly AppDbContext _db;

    public SyncScheduleQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<ScheduledProject>> ListScheduledAsync(CancellationToken ct)
        => await _db.Projects.AsNoTracking()
            .Where(project => project.AutoSyncMode != AutoSyncMode.Off && project.ArchivedAt == null)
            .OrderBy(project => project.Id)
            .Select(project => new ScheduledProject(project.Id, project.AutoSyncMode, project.LastFullSyncAt != null, false))
            .ToListAsync(ct);

    public Task<ScheduledProject?> GetAsync(Guid projectId, CancellationToken ct)
        => _db.Projects.AsNoTracking()
            .Where(project => project.Id == projectId)
            .Select(project => new ScheduledProject(project.Id, project.AutoSyncMode, project.LastFullSyncAt != null, project.ArchivedAt != null))
            .FirstOrDefaultAsync(ct);

    public async Task<ImportHistory> GetImportHistoryAsync(Guid projectId, DateTimeOffset weekStart, CancellationToken ct)
    {
        // A recomputation never asks the tracker: it is not an import.
        var imports = _db.SyncRuns.AsNoTracking().Where(run => run.ProjectId == projectId && run.Kind != SyncKind.Recompute);

        var lastSuccess = await imports
            .Where(run => run.Status == SyncStatus.Succeeded)
            .OrderByDescending(run => run.CreatedAt)
            .Select(run => new { run.CreatedAt, run.FinishedAt })
            .FirstOrDefaultAsync(ct);

        var failed = imports.Where(run => run.Status == SyncStatus.Failed);
        if (lastSuccess is not null)
        {
            var since = lastSuccess.CreatedAt;
            failed = failed.Where(run => run.CreatedAt > since);
        }

        var fullDone = await imports.AnyAsync(
            run => run.Kind == SyncKind.Full
                   && run.CreatedAt >= weekStart
                   && (run.RequestedByUserId == null || run.Status == SyncStatus.Succeeded),
            ct);

        var credentialsUpdatedAt = await _db.TrackerConnections.AsNoTracking()
            .Where(connection => _db.Projects.Any(project => project.Id == projectId && project.ConnectionId == connection.Id))
            .Select(connection => connection.CredentialsUpdatedAt)
            .FirstOrDefaultAsync(ct);

        // The failed runs of the schedule that used the credentials the connection has now.
        var scheduled = failed.Where(run => run.RequestedByUserId == null);
        if (credentialsUpdatedAt is { } replaced)
        {
            scheduled = scheduled.Where(run => (run.StartedAt ?? run.CreatedAt) > replaced);
        }

        var lastScheduledFailure = await scheduled.MaxAsync(run => run.FinishedAt, ct);
        var rejected = await scheduled.AnyAsync(
            run => run.Error != null && run.Error.StartsWith(TrackerErrors.CredentialsRejectedCode), ct);

        return new ImportHistory(
            lastSuccess?.CreatedAt,
            lastSuccess?.FinishedAt,
            await failed.CountAsync(ct),
            fullDone,
            lastScheduledFailure,
            rejected);
    }
}
