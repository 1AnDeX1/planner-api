using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of the projects: projections only, no aggregate is loaded.</summary>
public sealed class ProjectQueries : IProjectQueries
{
    private readonly AppDbContext _db;

    public ProjectQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<ProjectRow>> ListForUserAsync(Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var projects =
            from member in _db.Set<ProjectMember>().AsNoTracking()
            join project in _db.Projects.AsNoTracking() on member.ProjectId equals project.Id
            join connection in _db.TrackerConnections.AsNoTracking() on project.ConnectionId equals connection.Id
            where member.UserId == userId && project.ArchivedAt == null
            select new { Project = project, TrackerType = connection.Type, connection.AllowIssueCreation };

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
                row.Project.WorkDayMinutes,
                row.Project.ForecastParameters,
                row.AllowIssueCreation))
            .ToListAsync(ct);

        return new PagedResult<ProjectRow>(items, page, pageSize, total);
    }

    public async Task<ProjectRow?> GetDetailsAsync(Guid projectId, CancellationToken ct)
        => await (
                from project in _db.Projects.AsNoTracking()
                join connection in _db.TrackerConnections.AsNoTracking() on project.ConnectionId equals connection.Id
                where project.Id == projectId
                select new ProjectRow(
                    project.Id,
                    project.ConnectionId,
                    project.Name,
                    project.ExternalKey,
                    connection.Type,
                    project.WorkDayMinutes,
                    project.ForecastParameters,
                    connection.AllowIssueCreation))
            .FirstOrDefaultAsync(ct);


    public async Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId, CancellationToken ct)
        => await _db.Set<ProjectMember>().AsNoTracking().Where(member => member.ProjectId == projectId).ToListAsync(ct);

    public async Task<ForecastParameters> GetForecastParametersAsync(Guid projectId, CancellationToken ct)
        => await _db.Projects.AsNoTracking()
               .Where(project => project.Id == projectId)
               .Select(project => project.ForecastParameters)
               .SingleOrDefaultAsync(ct)
           ?? throw new InvalidOperationException($"The project {projectId} does not exist.");
}
