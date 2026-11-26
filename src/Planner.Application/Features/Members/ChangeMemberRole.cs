using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Members;

public sealed record ChangeMemberRoleCommand(Guid ProjectId, Guid UserId, string? Role) : ICommand<MemberDto>;

public sealed class ChangeMemberRoleValidator : AbstractValidator<ChangeMemberRoleCommand>
{
    public ChangeMemberRoleValidator()
    {
        RuleFor(x => x.Role)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(role => MemberRoles.TryParse(role, out _)).WithErrorCode("invalid");
    }
}

/// <summary>
/// Changes the role of a member. The last team lead cannot be lowered (<c>member.last_team_lead</c>); the same role again is a
/// successful no-op without an audit entry.
/// </summary>
public sealed class ChangeMemberRoleHandler : ICommandHandler<ChangeMemberRoleCommand, MemberDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly IIdentityService _identity;
    private readonly IAuditLog _audit;

    public ChangeMemberRoleHandler(
        IProjectAccess access,
        IProjectRepository projects,
        IIdentityService identity,
        IAuditLog audit)
    {
        _access = access;
        _projects = projects;
        _identity = identity;
        _audit = audit;
    }

    public async Task<Result<MemberDto>> HandleAsync(ChangeMemberRoleCommand command, CancellationToken ct)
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

        if (!MemberRoles.TryParse(command.Role, out var role))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["role"] = ["invalid"] });
        }

        var lowersLastTeamLead = member.Role == ProjectRole.TeamLead
                                 && role != ProjectRole.TeamLead
                                 && project.Members.Count(candidate => candidate.Role == ProjectRole.TeamLead) == 1;
        if (lowersLastTeamLead)
        {
            return Error.Conflict(MemberErrors.LastTeamLeadCode);
        }

        var from = member.Role;
        if (project.ChangeMemberRole(command.UserId, role))
        {
            _audit.Record(new AuditRecord(
                AuditActions.MemberRoleChanged,
                project.Id,
                "user",
                command.UserId.ToString(),
                new Dictionary<string, object?> { ["from"] = MemberRoles.Name(from), ["to"] = MemberRoles.Name(role) }));
        }

        var users = await _identity.ListByIdsAsync([command.UserId], ct);
        return users.Count == 0 ? Error.NotFound(MemberErrors.NotFoundCode) : MemberDto.From(member, users[0]);
    }
}
