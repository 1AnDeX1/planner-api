using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

/// <summary>A team lead's decision about one status. Both parts are nullable so that a missing one is reported as <c>required</c>.</summary>
public sealed record StatusRoleChange(Guid? StatusId, StatusRole? Role);

public sealed record UpdateStatusMappingCommand(Guid ProjectId, IReadOnlyList<StatusRoleChange>? Statuses) : ICommand<StatusMappingResult>;

public sealed record StatusMappingResult(int MappingVersion, bool Changed, IReadOnlyList<ProjectStatusDto> Statuses);

public sealed class UpdateStatusMappingValidator : AbstractValidator<UpdateStatusMappingCommand>
{
    public UpdateStatusMappingValidator()
    {
        RuleFor(x => x.Statuses).NotNull().WithErrorCode("required");

        RuleForEach(x => x.Statuses).ChildRules(change =>
        {
            change.RuleFor(x => x.StatusId).Must(id => id is { } value && value != Guid.Empty).WithErrorCode("required");
            change.RuleFor(x => x.Role)
                .Cascade(CascadeMode.Stop)
                .NotNull().WithErrorCode("required")
                .IsInEnum().WithErrorCode("invalid_format");
        }).When(x => x.Statuses is not null);

        // The same status twice is ambiguous (two roles for one status), so it is refused instead of resolved silently.
        RuleFor(x => x.Statuses)
            .Must(list => list!.Where(change => change.StatusId is not null).Select(change => change.StatusId).Distinct().Count()
                          == list!.Count(change => change.StatusId is not null))
            .WithErrorCode("duplicate_status")
            .When(x => x.Statuses is not null);
    }
}

/// <summary>
/// Confirms (and possibly changes) the roles of some statuses. Roles that really change bump the mapping and index versions
/// and are audited and followed by a recomputation; confirming a role without changing it only marks it confirmed. At least one status must stay <c>inWork</c>.
/// </summary>
public sealed class UpdateStatusMappingHandler(
    IProjectAccess access,
    IProjectRepository projects,
    IAuditLog audit,
    IUnitOfWork unitOfWork,
    IRecomputeRequester recompute,
    TimeProvider timeProvider) : ICommandHandler<UpdateStatusMappingCommand, StatusMappingResult>
{
    public async Task<Result<StatusMappingResult>> HandleAsync(UpdateStatusMappingCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound(ProjectErrors.NotFoundCode);
        }

        var requested = command.Statuses!.ToDictionary(change => change.StatusId!.Value, change => change.Role!.Value);

        if (requested.Keys.Any(id => project.Statuses.All(status => status.Id != id)))
        {
            return StatusesError("unknown_status");
        }

        // Checked before anything is changed: the project must keep a status that counts as work.
        var staysCounted = project.Statuses.Any(status => (requested.TryGetValue(status.Id, out var role) ? role : status.Role) == StatusRole.InWork);
        if (!staysCounted)
        {
            return StatusesError("no_in_work_status");
        }

        var changes = project.Statuses
            .Where(status => requested.TryGetValue(status.Id, out var role) && role != status.Role)
            .Select(status => new Dictionary<string, object?>
            {
                ["statusId"] = status.Id,
                ["from"] = ProjectStatusDto.RoleName(status.Role),
                ["to"] = ProjectStatusDto.RoleName(requested[status.Id]),
            })
            .ToArray();

        var changed = project.ApplyStatusRoles(requested, timeProvider.GetUtcNow());
        if (changed)
        {
            audit.Record(new AuditRecord(
                AuditActions.StatusMappingChanged,
                project.Id,
                "project",
                project.Id.ToString(),
                new Dictionary<string, object?> { ["changes"] = changes }));

            // The active time of every stored issue depends on the roles: once the change is committed, recompute (no tracker involved).
            unitOfWork.OnCommitted(token => recompute.RequestAsync(project.Id, token));
        }

        return new StatusMappingResult(project.MappingVersion, changed, ProjectStatusDto.FromAll(project.Statuses));
    }

    private static Error StatusesError(string code)
        => Error.Validation("validation.failed", new Dictionary<string, string[]> { ["statuses"] = [code] });
}
