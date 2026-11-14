using Planner.Domain.Sync;

namespace Planner.Application.Abstractions.Persistence;

public interface ISyncRunRepository
{
    /// <summary>The tracked run, or null.</summary>
    Task<SyncRun?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Whether the project has a queued or running run.</summary>
    Task<bool> HasActiveAsync(Guid projectId, CancellationToken ct);

    /// <summary>
    /// Fails the project's queued or running runs whose <c>COALESCE(started_at, created_at)</c> is before <paramref name="olderThan"/>
    /// (their process is presumed dead, or their job was lost) with the code <c>stale</c>; returns how many.
    /// </summary>
    Task<int> FailStaleAsync(Guid projectId, DateTimeOffset olderThan, DateTimeOffset now, CancellationToken ct);

    void Add(SyncRun run);
}
