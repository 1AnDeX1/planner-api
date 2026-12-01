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

    public async Task<IReadOnlyList<Issue>> ListAsync(IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
        => await _db.Issues.Where(issue => issueIds.Contains(issue.Id)).ToListAsync(ct);

    public void Release(IReadOnlyCollection<Issue> issues)
    {
        foreach (var issue in issues)
        {
            var entry = _db.Entry(issue);

            // The owned features first: they are entries of their own.
            foreach (var reference in new[] { entry.Reference(i => i.Features), entry.Reference(i => i.FinalFeatures) })
            {
                if (reference.TargetEntry is { } owned)
                {
                    owned.State = EntityState.Detached;
                }
            }

            entry.State = EntityState.Detached;
        }
    }

    public void Add(Issue issue) => _db.Issues.Add(issue);

    // A transaction-level advisory lock of PostgreSQL (there is nothing like it in LINQ); the second argument keeps its keys apart from others'.
    public async Task LockFeaturesAsync(Guid projectId, CancellationToken ct)
    {
        var key = projectId.ToString("N");
        await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 20))", ct);
    }
}
