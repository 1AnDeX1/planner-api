using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Who has confirmed a tracker account. Answers with user ids and yes/no; the accounts themselves are never read.</summary>
public sealed class TrackerLinkQueries : ITrackerLinkQueries
{
    private readonly AppDbContext _db;

    public TrackerLinkQueries(AppDbContext db)
    {
        _db = db;
    }

    public Task<bool> HasLinkAsync(Guid connectionId, Guid userId, CancellationToken ct)
        => _db.TrackerPeople.AsNoTracking().AnyAsync(person => person.ConnectionId == connectionId && person.LinkedUserId == userId, ct);

    public async Task<IReadOnlyList<Guid>> ListLinkedMemberIdsAsync(Guid projectId, CancellationToken ct)
        => await (
                from member in _db.Set<ProjectMember>().AsNoTracking()
                join project in _db.Projects.AsNoTracking() on member.ProjectId equals project.Id
                join person in _db.TrackerPeople.AsNoTracking() on project.ConnectionId equals person.ConnectionId
                where member.ProjectId == projectId && person.LinkedUserId == member.UserId
                select member.UserId)
            .Distinct()
            .ToListAsync(ct);
}
