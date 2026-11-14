using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class TrackerConnectionRepository(AppDbContext db) : ITrackerConnectionRepository
{
    public Task<TrackerConnection?> GetAsync(Guid id, CancellationToken ct)
        => db.TrackerConnections.FirstOrDefaultAsync(connection => connection.Id == id, ct);

    public Task<bool> ExistsAsync(Guid ownerUserId, TrackerType type, string normalizedBaseUrl, CancellationToken ct)
        => db.TrackerConnections.AsNoTracking().AnyAsync(
            connection => connection.OwnerUserId == ownerUserId && connection.Type == type && connection.BaseUrl == normalizedBaseUrl,
            ct);

    public Task<bool> HasProjectsAsync(Guid connectionId, CancellationToken ct)
        => db.Projects.AsNoTracking().AnyAsync(project => project.ConnectionId == connectionId, ct);

    public void Add(TrackerConnection connection) => db.TrackerConnections.Add(connection);

    public void Remove(TrackerConnection connection) => db.TrackerConnections.Remove(connection);
}
