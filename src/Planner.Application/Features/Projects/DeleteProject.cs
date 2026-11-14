using FluentValidation;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Auditing;

namespace Planner.Application.Features.Projects;

/// <summary><paramref name="ConfirmKey"/> must be the tracker key of the project (compared without regard to case).</summary>
public sealed record DeleteProjectCommand(Guid ProjectId, string? ConfirmKey) : ICommand<Unit>;

public sealed class DeleteProjectValidator : AbstractValidator<DeleteProjectCommand>
{
    public DeleteProjectValidator()
    {
        RuleFor(x => x.ConfirmKey).NotEmpty().WithErrorCode("required");
    }
}

/// <summary>
/// Disconnects the project and deletes everything Planner stored for it: issues, history, forecasts, runs, members, statuses.
/// The people of the tracker and the connection stay (they may serve other projects). Not undoable. The audit entry is written in the
/// same transaction and outlives the project. A project with a queued or running import cannot be deleted.
/// </summary>
public sealed class DeleteProjectHandler(
    IProjectAccess access,
    IProjectQueries queries,
    IProjectRepository projects,
    ISyncRunRepository runs,
    IAuditLog audit,
    IOptions<SyncOptions> syncOptions,
    TimeProvider timeProvider) : ICommandHandler<DeleteProjectCommand, Unit>
{
    public async Task<Result<Unit>> HandleAsync(DeleteProjectCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await queries.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (!string.Equals(command.ConfirmKey!.Trim(), project.ExternalKey, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["confirmKey"] = ["mismatch"] });
        }

        // A run that died long ago must not keep the project from being deleted (the same rule as for starting a run).
        var now = timeProvider.GetUtcNow();
        await runs.FailStaleAsync(project.Id, now - TimeSpan.FromMinutes(syncOptions.Value.StaleRunMinutes), now, ct);
        if (await runs.HasActiveAsync(project.Id, ct))
        {
            return Error.Conflict(SyncErrors.AlreadyRunningCode);
        }

        var issueCount = await projects.DeleteWithDataAsync(project.Id, ct);

        audit.Record(new AuditRecord(
            AuditActions.ProjectDeleted,
            project.Id,
            "project",
            project.Id.ToString(),
            new Dictionary<string, object?> { ["externalKey"] = project.ExternalKey, ["issueCount"] = issueCount }));

        return Unit.Value;
    }
}
