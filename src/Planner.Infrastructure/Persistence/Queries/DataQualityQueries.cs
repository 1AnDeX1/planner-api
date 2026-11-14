using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence.Rows;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// The numbers of the data quality report (docs/DATABASE.md, section 6, query 4). Issues deleted in the tracker are not counted anywhere.
/// Each number is its own small query: the report is read rarely, and every one of them can use an index.
/// </summary>
public sealed class DataQualityQueries(AppDbContext db) : IDataQualityQueries
{
    public async Task<DataQualityData> GetAsync(Guid projectId, CancellationToken ct)
    {
        var stored = db.Issues.AsNoTracking().Where(issue => issue.ProjectId == projectId && !issue.DeletedInTracker);
        var completed = stored.Where(issue => issue.CompletedAt != null);
        var eligible = stored.Where(issue => issue.IsEligible);

        var completedCount = await completed.CountAsync(ct);
        var eligibleCount = await eligible.CountAsync(ct);

        var ineligible = await stored
            .Where(issue => !issue.IsEligible && issue.IneligibleReason != null)
            .GroupBy(issue => issue.IneligibleReason!.Value)
            .Select(group => new IneligibleReasonCountDto(group.Key, group.Count()))
            .ToListAsync(ct);

        var snapshotQuality = await completed
            .GroupBy(issue => issue.SnapshotQuality)
            .Select(group => new SnapshotQualityCountDto(group.Key, group.Count()))
            .ToListAsync(ct);

        var range = eligibleCount == 0
            ? null
            : new CompletedRangeDto(
                (await eligible.MinAsync(issue => issue.CompletedAt, ct))!.Value,
                (await eligible.MaxAsync(issue => issue.CompletedAt, ct))!.Value);

        var withComplexity = await eligible.CountAsync(issue => issue.Features != null && issue.Features.Complexity != null, ct);

        var types = await FacetsQueries.EligibleTypesAsync(db, projectId, ct);
        var components = await FacetsQueries.EligibleComponentsAsync(db, projectId, ct);

        var versions = await db.Projects.AsNoTracking()
            .Where(project => project.Id == projectId)
            .Select(project => new ProjectVersions(project.MappingVersion, project.ComplexityMappingVersion))
            .SingleAsync(ct);
        var stale = await ImportQueries.StaleIssues(db, projectId, versions.MappingVersion, versions.ComplexityMappingVersion).CountAsync(ct);

        var lastSync = await db.SyncRuns.AsNoTracking()
            .Where(run => run.ProjectId == projectId)
            .OrderByDescending(run => run.StartedAt)
            .ThenByDescending(run => run.Id)
            .Select(run => new LastSyncDto(run.Kind, run.Status, run.FinishedAt))
            .FirstOrDefaultAsync(ct);

        var withRawHistory = await db.Set<IssueRawHistoryRow>().AsNoTracking()
            .Join(completed, row => row.IssueId, issue => issue.Id, (row, _) => row.IssueId)
            .CountAsync(ct);

        return new DataQualityData(
            completedCount,
            eligibleCount,
            [.. ineligible.OrderByDescending(item => item.Count).ThenBy(item => item.Reason)],
            [.. snapshotQuality.OrderByDescending(item => item.Count).ThenBy(item => item.Quality)],
            range,
            eligibleCount == 0 ? 0 : (double)withComplexity / eligibleCount,
            await UnconfirmedStatusesAsync(projectId, stored, ct),
            [.. types.Select(row => new EligibleGroupDto(row.Value, row.Count, row.Count < DataQualityData.LowDataBelow))],
            [.. components.Select(row => new EligibleGroupDto(row.Value, row.Count, row.Count < DataQualityData.LowDataBelow))],
            lastSync,
            stale,
            completedCount == 0 ? 0 : (double)withRawHistory / completedCount);
    }

    // Statuses whose role is still the system's guess and that some issue actually passed through (a status nobody was ever in does not matter).
    private async Task<IReadOnlyList<UnconfirmedStatusDto>> UnconfirmedStatusesAsync(Guid projectId, IQueryable<Issue> stored, CancellationToken ct)
    {
        var statuses = await db.Set<ProjectStatus>().AsNoTracking()
            .Where(status => status.ProjectId == projectId && status.RoleSource == RoleSource.Auto)
            .ToListAsync(ct);
        if (statuses.Count == 0)
        {
            return [];
        }

        var statusIds = statuses.Select(status => status.Id).ToArray();
        var counts = await db.Set<StatusInterval>().AsNoTracking()
            .Where(interval => statusIds.Contains(interval.ProjectStatusId))
            .Join(stored, interval => interval.IssueId, issue => issue.Id, (interval, _) => new { interval.ProjectStatusId, interval.IssueId })
            .GroupBy(pair => pair.ProjectStatusId)
            .Select(group => new { StatusId = group.Key, Issues = group.Select(pair => pair.IssueId).Distinct().Count() })
            .ToListAsync(ct);

        var issueCounts = counts.ToDictionary(item => item.StatusId, item => item.Issues);
        return
        [
            .. statuses
                .Where(status => issueCounts.ContainsKey(status.Id))
                .OrderByDescending(status => issueCounts[status.Id])
                .ThenBy(status => status.Name, StringComparer.Ordinal)
                .Select(status => new UnconfirmedStatusDto(status.Id, status.Name, status.TrackerCategory, status.Role, issueCounts[status.Id])),
        ];
    }
}
