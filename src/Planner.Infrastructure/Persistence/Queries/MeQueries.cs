using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Me;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of <c>GET /me</c>: a projection, no aggregates are loaded.</summary>
public sealed class MeQueries : IMeQueries
{
    private readonly AppDbContext _db;

    public MeQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct)
        => await (
                from member in _db.Set<ProjectMember>().AsNoTracking()
                join project in _db.Projects.AsNoTracking() on member.ProjectId equals project.Id
                where member.UserId == userId && project.ArchivedAt == null
                orderby project.Name
                select new MembershipDto(project.Id, project.Name, member.Role))
            .ToListAsync(ct);
}
