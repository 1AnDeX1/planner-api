using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Connections;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of the connections: projections only. The encrypted credentials are never selected.</summary>
public sealed class ConnectionQueries(AppDbContext db) : IConnectionQueries
{
    public async Task<IReadOnlyList<ConnectionDto>> ListByOwnerAsync(Guid ownerUserId, CancellationToken ct)
        => await db.TrackerConnections
            .AsNoTracking()
            .Where(connection => connection.OwnerUserId == ownerUserId)
            .OrderBy(connection => connection.DisplayName)
            .ThenBy(connection => connection.CreatedAt)
            .Select(connection => new ConnectionDto(
                connection.Id,
                connection.Type,
                connection.DisplayName,
                connection.BaseUrl,
                connection.AuthMode,
                connection.Status,
                connection.AuthMode != AuthMode.None,
                connection.LastCheckedAt,
                connection.CreatedAt))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<LinkedProjectRef>> ListLinkedProjectsAsync(Guid connectionId, CancellationToken ct)
        => await db.Projects
            .AsNoTracking()
            .Where(project => project.ConnectionId == connectionId)
            .Select(project => new LinkedProjectRef(project.ExternalId, project.ExternalKey))
            .ToListAsync(ct);
}
