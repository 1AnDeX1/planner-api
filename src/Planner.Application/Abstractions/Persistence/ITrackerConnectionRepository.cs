using Planner.Domain.Integrations;

namespace Planner.Application.Abstractions.Persistence;

public interface ITrackerConnectionRepository
{
    Task<TrackerConnection?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Whether the owner already has a connection to the same tracker address (<paramref name="normalizedBaseUrl"/> is as stored).</summary>
    Task<bool> ExistsAsync(Guid ownerUserId, TrackerType type, string normalizedBaseUrl, CancellationToken ct);

    Task<bool> HasProjectsAsync(Guid connectionId, CancellationToken ct);

    void Add(TrackerConnection connection);

    void Remove(TrackerConnection connection);
}
