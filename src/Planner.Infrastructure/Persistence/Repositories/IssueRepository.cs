using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class IssueRepository(AppDbContext db) : IIssueRepository
{
    public Task<Issue?> GetByExternalIdAsync(Guid projectId, string externalId, CancellationToken ct)
        => WithTimeline().FirstOrDefaultAsync(issue => issue.ProjectId == projectId && issue.ExternalId == externalId, ct);

    public Task<Issue?> GetAsync(Guid issueId, CancellationToken ct)
        => WithTimeline().FirstOrDefaultAsync(issue => issue.Id == issueId, ct);

    public void Add(Issue issue) => db.Issues.Add(issue);

    // The snapshot is an owned type and always comes with the issue; the intervals are loaded in the order of the history.
    private IQueryable<Issue> WithTimeline()
        => db.Issues.Include(issue => issue.Intervals.OrderBy(interval => interval.Seq)).AsSplitQuery();
}
