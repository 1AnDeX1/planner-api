using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>Read side of the projects: projections, no aggregates are loaded.</summary>
public interface IProjectQueries
{
    /// <summary>Projects the user belongs to (not archived), by name.</summary>
    Task<PagedResult<ProjectRow>> ListForUserAsync(Guid userId, int page, int pageSize, CancellationToken ct);

    Task<ProjectRow?> GetDetailsAsync(Guid projectId, CancellationToken ct);

    /// <summary>The statuses of the project in workflow order (statuses without a position last).</summary>
    Task<IReadOnlyList<ProjectStatusDto>> ListStatusesAsync(Guid projectId, CancellationToken ct);

    /// <summary>The members of the project (read only: no aggregate, no statuses). Callers have checked access already.</summary>
    Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId, CancellationToken ct);

    /// <summary>The forecast parameters of the project. Throws when the project does not exist (callers have checked access already).</summary>
    Task<ForecastParameters> GetForecastParametersAsync(Guid projectId, CancellationToken ct);
}
