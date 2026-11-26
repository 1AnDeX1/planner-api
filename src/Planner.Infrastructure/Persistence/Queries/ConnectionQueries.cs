using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Connections;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// Read side of the connections: projections only. The encrypted credentials are never selected. <c>CanCreateIssues</c> is left false:
/// the handler asks the adapters.
/// </summary>
public sealed class ConnectionQueries : IConnectionQueries
{
    private readonly AppDbContext _db;

    public ConnectionQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<ConnectionDto>> ListByOwnerAsync(Guid ownerUserId, CancellationToken ct)
        => await _db.TrackerConnections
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
                connection.CreatedAt,
                connection.AllowIssueCreation,
                false))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<LinkedProjectRef>> ListLinkedProjectsAsync(Guid connectionId, CancellationToken ct)
        => await _db.Projects
            .AsNoTracking()
            .Where(project => project.ConnectionId == connectionId)
            .Select(project => new LinkedProjectRef(project.ExternalId, project.ExternalKey))
            .ToListAsync(ct);
}
