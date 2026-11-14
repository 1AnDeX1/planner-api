using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Eligible issues that still exist in the tracker; served by the partial index <c>ix_issue_eligible_completed</c>.</summary>
public sealed class ProjectReadinessProvider(AppDbContext db) : IProjectReadinessProvider
{
    public Task<int> GetEligibleCountAsync(Guid projectId, CancellationToken ct)
        => db.Issues.AsNoTracking().CountAsync(issue => issue.ProjectId == projectId && issue.IsEligible && !issue.DeletedInTracker, ct);
}
