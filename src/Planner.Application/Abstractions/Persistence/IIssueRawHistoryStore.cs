namespace Planner.Application.Abstractions.Persistence;

/// <summary>The cleaned change history of an issue as it was fetched (docs/DATABASE.md, 4.9).</summary>
public sealed record RawHistory(string PayloadJson, string SourceVersion, DateTimeOffset FetchedAt);

/// <summary>
/// Raw history lets the snapshot, the intervals and the story points be derived again without asking the tracker.
/// It is not part of the <c>Issue</c> aggregate.
/// </summary>
public interface IIssueRawHistoryStore
{
    /// <summary>Inserts or replaces the history of the issue (one row per issue). The issue must already be saved.</summary>
    Task UpsertAsync(Guid issueId, string payloadJson, string sourceVersion, DateTimeOffset fetchedAt, CancellationToken ct);

    Task<RawHistory?> GetAsync(Guid issueId, CancellationToken ct);
}
