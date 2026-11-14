using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Who has confirmed a tracker account. Answers with user ids and yes/no; the accounts themselves are never read.</summary>
public sealed class TrackerLinkQueries(AppDbContext db) : ITrackerLinkQueries
{
    public Task<bool> HasLinkAsync(Guid connectionId, Guid userId, CancellationToken ct)
        => db.TrackerPeople.AsNoTracking().AnyAsync(person => person.ConnectionId == connectionId && person.LinkedUserId == userId, ct);

    public async Task<IReadOnlyList<Guid>> ListLinkedMemberIdsAsync(Guid projectId, CancellationToken ct)
        => await (
                from member in db.Set<ProjectMember>().AsNoTracking()
                join project in db.Projects.AsNoTracking() on member.ProjectId equals project.Id
                join person in db.TrackerPeople.AsNoTracking() on project.ConnectionId equals person.ConnectionId
                where member.ProjectId == projectId && person.LinkedUserId == member.UserId
                select member.UserId)
            .Distinct()
            .ToListAsync(ct);
}
