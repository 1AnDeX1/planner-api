using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of the projects: projections only, no aggregate is loaded.</summary>
public sealed class ProjectQueries(AppDbContext db) : IProjectQueries
{
    public async Task<PagedResult<ProjectRow>> ListForUserAsync(Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var projects =
            from member in db.Set<ProjectMember>().AsNoTracking()
            join project in db.Projects.AsNoTracking() on member.ProjectId equals project.Id
            join connection in db.TrackerConnections.AsNoTracking() on project.ConnectionId equals connection.Id
            where member.UserId == userId && project.ArchivedAt == null
            select new { Project = project, TrackerType = connection.Type };

        var total = await projects.CountAsync(ct);
        var items = await projects
            .OrderBy(row => row.Project.Name)
            .ThenBy(row => row.Project.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(row => new ProjectRow(
                row.Project.Id,
                row.Project.ConnectionId,
                row.Project.Name,
                row.Project.ExternalKey,
                row.TrackerType,
                row.Project.WorkCalendar,
                row.Project.MappingVersion,
                row.Project.ForecastParameters,
                row.Project.ComplexityMapping))
            .ToListAsync(ct);

        return new PagedResult<ProjectRow>(items, page, pageSize, total);
    }

    public async Task<ProjectRow?> GetDetailsAsync(Guid projectId, CancellationToken ct)
        => await (
                from project in db.Projects.AsNoTracking()
                join connection in db.TrackerConnections.AsNoTracking() on project.ConnectionId equals connection.Id
                where project.Id == projectId
                select new ProjectRow(
                    project.Id,
                    project.ConnectionId,
                    project.Name,
                    project.ExternalKey,
                    connection.Type,
                    project.WorkCalendar,
                    project.MappingVersion,
                    project.ForecastParameters,
                    project.ComplexityMapping))
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ProjectStatusDto>> ListStatusesAsync(Guid projectId, CancellationToken ct)
    {
        var statuses = await db.Set<ProjectStatus>()
            .AsNoTracking()
            .Where(status => status.ProjectId == projectId)
            .ToListAsync(ct);

        // Ordering and the role suggestion are domain functions, so they run in memory.
        return ProjectStatusDto.FromAll(statuses);
    }

    public async Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId, CancellationToken ct)
        => await db.Set<ProjectMember>().AsNoTracking().Where(member => member.ProjectId == projectId).ToListAsync(ct);

    public async Task<ForecastParameters> GetForecastParametersAsync(Guid projectId, CancellationToken ct)
        => await db.Projects.AsNoTracking()
               .Where(project => project.Id == projectId)
               .Select(project => project.ForecastParameters)
               .SingleOrDefaultAsync(ct)
           ?? throw new InvalidOperationException($"The project {projectId} does not exist.");
}
