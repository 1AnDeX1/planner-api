using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>One query to <c>project_member</c> by <c>(projectId, current user)</c>; a missing row means "not found" for both a foreign and a nonexistent project.</summary>
public sealed class ProjectAccess(AppDbContext db, ICurrentUser currentUser) : IProjectAccess
{
    public const string NotFoundCode = "project.not_found";
    public const string TeamLeadRequiredCode = "project.team_lead_required";
    public const string UnauthorizedCode = "auth.unauthorized";

    public Task<Result<ProjectMembership>> RequireMemberAsync(Guid projectId, CancellationToken ct)
        => RequireAsync(projectId, teamLeadRequired: false, ct);

    public Task<Result<ProjectMembership>> RequireTeamLeadAsync(Guid projectId, CancellationToken ct)
        => RequireAsync(projectId, teamLeadRequired: true, ct);

    private async Task<Result<ProjectMembership>> RequireAsync(Guid projectId, bool teamLeadRequired, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(UnauthorizedCode);
        }

        var membership = await db.Set<ProjectMember>()
            .AsNoTracking()
            .Where(member => member.ProjectId == projectId && member.UserId == userId)
            .Select(member => new { member.Role })
            .FirstOrDefaultAsync(ct);

        if (membership is null)
        {
            return Error.NotFound(NotFoundCode);
        }

        if (teamLeadRequired && membership.Role != ProjectRole.TeamLead)
        {
            return Error.Forbidden(TeamLeadRequiredCode);
        }

        return new ProjectMembership(projectId, userId, membership.Role);
    }
}
