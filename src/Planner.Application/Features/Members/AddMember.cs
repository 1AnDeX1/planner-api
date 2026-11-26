using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;

namespace Planner.Application.Features.Members;

/// <summary><paramref name="Role"/> is <c>developer</c> or <c>teamLead</c>.</summary>
public sealed record AddMemberCommand(Guid ProjectId, string? Email, string? Role) : ICommand<MemberDto>;

public sealed class AddMemberValidator : AbstractValidator<AddMemberCommand>
{
    public const int MaxEmailLength = 254;

    public AddMemberValidator()
    {
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(email => email!.Trim().Length <= MaxEmailLength).WithErrorCode("too_long")
            .Must(email => new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email!.Trim())).WithErrorCode("invalid_format");

        RuleFor(x => x.Role)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(role => MemberRoles.TryParse(role, out _)).WithErrorCode("invalid");
    }
}

/// <summary>
/// Gives a registered, active user access to the project by their address. There are no invitations: the user must already have an account
/// (an unknown address answers <c>member.user_not_found</c>, which tells a team lead whether an address is registered; ADR 0010).
/// The audit entry names the user by id, never by address.
/// </summary>
public sealed class AddMemberHandler : ICommandHandler<AddMemberCommand, MemberDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly IIdentityService _identity;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public AddMemberHandler(
        IProjectAccess access,
        IProjectRepository projects,
        IIdentityService identity,
        IAuditLog audit,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _identity = identity;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async Task<Result<MemberDto>> HandleAsync(AddMemberCommand command, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await _projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (!MemberRoles.TryParse(command.Role, out var role))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["role"] = ["invalid"] });
        }

        var user = await _identity.FindByEmailAsync(command.Email!.Trim().ToLowerInvariant(), ct);
        if (user is null || !user.IsActive)
        {
            return Error.NotFound(MemberErrors.UserNotFoundCode);
        }

        if (project.Members.Any(member => member.UserId == user.Id))
        {
            return Error.Conflict(MemberErrors.AlreadyExistsCode);
        }

        project.AddMember(user.Id, role, teamLead.Value.UserId, _timeProvider.GetUtcNow());
        _audit.Record(new AuditRecord(
            AuditActions.MemberAdded,
            project.Id,
            "user",
            user.Id.ToString(),
            new Dictionary<string, object?> { ["role"] = MemberRoles.Name(role) }));

        return MemberDto.From(project.Members.Single(member => member.UserId == user.Id), user);
    }
}
