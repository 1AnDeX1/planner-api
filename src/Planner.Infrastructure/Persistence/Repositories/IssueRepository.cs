using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class IssueRepository : IIssueRepository
{
    private readonly AppDbContext _db;

    public IssueRepository(AppDbContext db)
    {
        _db = db;
    }

    // The snapshot is an owned type and always comes with the issue.
    public Task<Issue?> GetByExternalIdAsync(Guid projectId, string externalId, CancellationToken ct)
        => _db.Issues.FirstOrDefaultAsync(issue => issue.ProjectId == projectId && issue.ExternalId == externalId, ct);

    public Task<Issue?> GetAsync(Guid issueId, CancellationToken ct)
        => _db.Issues.FirstOrDefaultAsync(issue => issue.Id == issueId, ct);

    public void Add(Issue issue) => _db.Issues.Add(issue);
}
