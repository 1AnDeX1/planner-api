using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Members;

public sealed record RemoveMemberCommand(Guid ProjectId, Guid UserId) : ICommand<Unit>;

/// <summary>
/// Takes a member's access away (a team lead may remove themselves when another team lead stays). The member's forecasts stay in the
/// database: only their author could read them, and the author has lost access; they are readable again if the user is added back.
/// </summary>
public sealed class RemoveMemberHandler : ICommandHandler<RemoveMemberCommand, Unit>
{
    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly IAuditLog _audit;

    public RemoveMemberHandler(IProjectAccess access, IProjectRepository projects, IAuditLog audit)
    {
        _access = access;
        _projects = projects;
        _audit = audit;
    }

    public async Task<Result<Unit>> HandleAsync(RemoveMemberCommand command, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await _projects.GetAsync(command.ProjectId, ct);
        var member = project?.Members.FirstOrDefault(candidate => candidate.UserId == command.UserId);
        if (project is null || member is null)
        {
            return Error.NotFound(MemberErrors.NotFoundCode);
        }

        var removesLastTeamLead = member.Role == ProjectRole.TeamLead
                                  && project.Members.Count(candidate => candidate.Role == ProjectRole.TeamLead) == 1;
        if (removesLastTeamLead)
        {
            return Error.Conflict(MemberErrors.LastTeamLeadCode);
        }

        var role = member.Role;
        project.RemoveMember(command.UserId);
        _audit.Record(new AuditRecord(
            AuditActions.MemberRemoved,
            project.Id,
            "user",
            command.UserId.ToString(),
            new Dictionary<string, object?> { ["role"] = MemberRoles.Name(role) }));

        return Unit.Value;
    }
}
