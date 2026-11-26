using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Forecasting;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// The concepts of the issues, kept in the columns <c>concepts</c>, <c>concepts_version</c> and <c>concepts_built_at</c> of <c>issue_features</c>.
/// Reads are LINQ; the write is a plain <c>UPDATE</c> of those three columns, because the aggregate of the issue is not loaded for it (the
/// extraction runs beside the import and must not rewrite what the import owns).
/// </summary>
public sealed class ConceptIndexStore : IConceptIndexStore
{
    private readonly AppDbContext _db;

    public ConceptIndexStore(AppDbContext db)
    {
        _db = db;
    }

    public async Task<ConceptIndexCounts> CountAsync(Guid projectId, string version, CancellationToken ct)
    {
        var usable = _db.Issues.AsNoTracking().Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker);

        var eligible = await usable.CountAsync(ct);
        var extracted = await usable.CountAsync(i => i.Features!.ConceptsVersion == version, ct);
        return new ConceptIndexCounts(extracted, eligible);
    }

    public async Task<IReadOnlyList<ConceptCandidate>> ListMissingAsync(Guid projectId, string version, int take, CancellationToken ct)
    {
        var rows = await _db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker)
            .Where(i => i.Features!.ConceptsVersion == null || i.Features!.ConceptsVersion != version)
            .OrderBy(i => i.CompletedAt)
            .ThenBy(i => i.Id)
            .Take(take)
            .Select(i => new { i.Id, i.Features!.Summary, i.Features!.Description })
            .ToListAsync(ct);

        return [.. rows.Select(row => new ConceptCandidate(row.Id, row.Summary, string.IsNullOrWhiteSpace(row.Description) ? null : row.Description))];
    }

    public async Task SaveAsync(IReadOnlyDictionary<Guid, IReadOnlyList<string>> concepts, string version, DateTimeOffset now, CancellationToken ct)
    {
        if (concepts.Count == 0)
        {
            return;
        }

        var at = now.ToUniversalTime();
        foreach (var (issueId, list) in concepts)
        {
            string[] array = [.. list];
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE issue_features SET concepts = {array}, concepts_version = {version}, concepts_built_at = {at} WHERE issue_id = {issueId}",
                ct);
        }
    }
}
