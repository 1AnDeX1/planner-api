using Planner.Application.Features.Connections;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>An already linked project of a connection, by its identifiers in the tracker.</summary>
public sealed record LinkedProjectRef(string ExternalId, string ExternalKey);

/// <summary>Read side of the connections: projections, no aggregates are loaded.</summary>
public interface IConnectionQueries
{
    /// <summary>The connections of the user, by display name. Never contains credentials.</summary>
    Task<IReadOnlyList<ConnectionDto>> ListByOwnerAsync(Guid ownerUserId, CancellationToken ct);

    Task<IReadOnlyList<LinkedProjectRef>> ListLinkedProjectsAsync(Guid connectionId, CancellationToken ct);
}
