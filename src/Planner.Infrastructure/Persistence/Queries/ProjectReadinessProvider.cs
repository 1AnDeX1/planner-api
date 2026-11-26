using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Eligible issues that still exist in the tracker, by source of the target time; served by the partial index <c>ix_issue_eligible_completed</c>.</summary>
public sealed class ProjectReadinessProvider : IProjectReadinessProvider
{
    private readonly AppDbContext _db;

    public ProjectReadinessProvider(AppDbContext db)
    {
        _db = db;
    }

    public async Task<EligibleBySource> GetEligibleAsync(Guid projectId, CancellationToken ct)
    {
        var rows = await _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && issue.IsEligible && !issue.DeletedInTracker)
            .GroupBy(issue => issue.TargetSource)
            .Select(group => new { Source = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        return new EligibleBySource(
            rows.Where(row => row.Source == TargetSource.Worklog).Sum(row => row.Count),
            rows.Where(row => row.Source == TargetSource.Estimate).Sum(row => row.Count));
    }
}
