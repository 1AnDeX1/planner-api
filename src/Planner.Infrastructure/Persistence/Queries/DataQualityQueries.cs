using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// The numbers of the data quality report (docs/DATABASE.md, section 6, query 4). Issues deleted in the tracker are not counted anywhere.
/// Each number is its own small query: the report is read rarely, and every one of them can use an index. Only counts and shares are
/// reported: nothing about people.
/// </summary>
public sealed class DataQualityQueries : IDataQualityQueries
{
    private readonly AppDbContext _db;

    public DataQualityQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<DataQualityData> GetAsync(Guid projectId, CancellationToken ct)
    {
        var stored = _db.Issues.AsNoTracking().Where(issue => issue.ProjectId == projectId && !issue.DeletedInTracker);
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

        // Completed issues by the source of the target time (an issue with neither is "none"), and how many of each are eligible.
        var bySource = await completed
            .GroupBy(issue => new { issue.TargetSource, issue.IsEligible })
            .Select(group => new { group.Key.TargetSource, group.Key.IsEligible, Count = group.Count() })
            .ToListAsync(ct);

        var origins = await eligible
            .Where(issue => issue.Features != null)
            .GroupBy(issue => issue.Features!.StoryPointsOrigin)
            .Select(group => new StoryPointsOriginCountDto(group.Key, group.Count()))
            .ToListAsync(ct);

        var noCompletedAt = await stored
            .Where(issue => issue.IneligibleReason == IneligibleReason.NoCompletedAt)
            .GroupBy(issue => issue.CompletionBeforeCreated)
            .Select(group => new { BeforeCreated = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        var types = await FacetsQueries.EligibleTypesAsync(_db, projectId, ct);
        var components = await FacetsQueries.EligibleComponentsAsync(_db, projectId, ct);

        var complexityVersion = await _db.Projects.AsNoTracking()
            .Where(project => project.Id == projectId)
            .Select(project => project.ComplexityMappingVersion)
            .SingleAsync(ct);
        var stale = await ImportQueries.StaleIssues(_db, projectId, complexityVersion).CountAsync(ct);

        var lastSync = await _db.SyncRuns.AsNoTracking()
            .Where(run => run.ProjectId == projectId)
            .OrderByDescending(run => run.StartedAt)
            .ThenByDescending(run => run.Id)
            .Select(run => new LastSyncDto(run.Kind, run.Status, run.FinishedAt))
            .FirstOrDefaultAsync(ct);

        int Count(TargetSource? source, bool? eligibleOnly = null)
            => bySource.Where(row => row.TargetSource == source && (eligibleOnly is null || row.IsEligible == eligibleOnly)).Sum(row => row.Count);

        TargetSourceCountDto Source(TargetSourceKind kind, TargetSource? source)
        {
            var count = Count(source);
            return new TargetSourceCountDto(kind, count, completedCount == 0 ? 0 : (double)count / completedCount, Count(source, true));
        }

        return new DataQualityData(
            completedCount,
            eligibleCount,
            new EligibleBySource(Count(TargetSource.Worklog, true), Count(TargetSource.Estimate, true)),
            [.. ineligible.OrderByDescending(item => item.Count).ThenBy(item => item.Reason)],
            [.. snapshotQuality.OrderByDescending(item => item.Count).ThenBy(item => item.Quality)],
            range,
            eligibleCount == 0 ? 0 : (double)withComplexity / eligibleCount,
            [Source(TargetSourceKind.Worklog, TargetSource.Worklog), Source(TargetSourceKind.Estimate, TargetSource.Estimate), Source(TargetSourceKind.None, null)],
            [.. origins.OrderBy(item => item.Origin)],
            new NoCompletedAtDto(noCompletedAt.Sum(row => row.Count), noCompletedAt.Where(row => row.BeforeCreated).Sum(row => row.Count)),
            [.. types.Select(row => new EligibleGroupDto(row.Value, row.Count, row.Count < DataQualityData.LowDataBelow))],
            [.. components.Select(row => new EligibleGroupDto(row.Value, row.Count, row.Count < DataQualityData.LowDataBelow))],
            lastSync,
            stale);
    }
}
