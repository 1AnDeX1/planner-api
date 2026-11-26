using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class TrackerConnectionRepository : ITrackerConnectionRepository
{
    private readonly AppDbContext _db;

    public TrackerConnectionRepository(AppDbContext db)
    {
        _db = db;
    }

    public Task<TrackerConnection?> GetAsync(Guid id, CancellationToken ct)
        => _db.TrackerConnections.FirstOrDefaultAsync(connection => connection.Id == id, ct);

    public Task<bool> ExistsAsync(Guid ownerUserId, TrackerType type, string normalizedBaseUrl, CancellationToken ct)
        => _db.TrackerConnections.AsNoTracking().AnyAsync(
            connection => connection.OwnerUserId == ownerUserId && connection.Type == type && connection.BaseUrl == normalizedBaseUrl,
            ct);

    public Task<bool> HasProjectsAsync(Guid connectionId, CancellationToken ct)
        => _db.Projects.AsNoTracking().AnyAsync(project => project.ConnectionId == connectionId, ct);

    public void Add(TrackerConnection connection) => _db.TrackerConnections.Add(connection);

    public void Remove(TrackerConnection connection) => _db.TrackerConnections.Remove(connection);
}
