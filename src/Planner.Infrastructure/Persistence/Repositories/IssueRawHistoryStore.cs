using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Infrastructure.Persistence.Rows;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class IssueRawHistoryStore(AppDbContext db) : IIssueRawHistoryStore
{
    // One statement, atomic against a concurrent upsert of the same issue; runs in the transaction of the context, if there is one.
    // The table name is part of the text on purpose: it cannot be a parameter (a test keeps it in step with the configuration).
    public async Task UpsertAsync(Guid issueId, string payloadJson, string sourceVersion, DateTimeOffset fetchedAt, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceVersion);

        var utc = fetchedAt.ToUniversalTime();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO planner.issue_raw_history (issue_id, payload, source_version, fetched_at)
            VALUES ({issueId}, {payloadJson}::jsonb, {sourceVersion}, {utc})
            ON CONFLICT (issue_id) DO UPDATE
            SET payload = EXCLUDED.payload, source_version = EXCLUDED.source_version, fetched_at = EXCLUDED.fetched_at
            """,
            ct);
    }

    public Task<RawHistory?> GetAsync(Guid issueId, CancellationToken ct)
        => db.Set<IssueRawHistoryRow>()
            .AsNoTracking()
            .Where(row => row.IssueId == issueId)
            .Select(row => new RawHistory(row.Payload, row.SourceVersion, row.FetchedAt))
            .FirstOrDefaultAsync(ct);
}
