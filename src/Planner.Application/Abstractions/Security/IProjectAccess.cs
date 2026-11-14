using Planner.Application.Common;
using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Security;

public sealed record ProjectMembership(Guid ProjectId, Guid UserId, ProjectRole Role);

/// <summary>
/// Authorization inside use cases. Not authenticated gives <c>Unauthorized</c>; not a member or no such project gives the same
/// <c>NotFound("project.not_found")</c> (the existence of a foreign project is not disclosed); a developer where a team lead
/// is required gives <c>Forbidden("project.team_lead_required")</c>.
/// </summary>
public interface IProjectAccess
{
    Task<Result<ProjectMembership>> RequireMemberAsync(Guid projectId, CancellationToken ct);

    Task<Result<ProjectMembership>> RequireTeamLeadAsync(Guid projectId, CancellationToken ct);
}
