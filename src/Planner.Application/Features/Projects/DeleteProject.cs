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
public sealed class DeleteProjectHandler : ICommandHandler<DeleteProjectCommand, Unit>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _queries;
    private readonly IProjectRepository _projects;
    private readonly ISyncRunRepository _runs;
    private readonly IAuditLog _audit;
    private readonly IOptions<SyncOptions> _syncOptions;
    private readonly TimeProvider _timeProvider;

    public DeleteProjectHandler(
        IProjectAccess access,
        IProjectQueries queries,
        IProjectRepository projects,
        ISyncRunRepository runs,
        IAuditLog audit,
        IOptions<SyncOptions> syncOptions,
        TimeProvider timeProvider)
    {
        _access = access;
        _queries = queries;
        _projects = projects;
        _runs = runs;
        _audit = audit;
        _syncOptions = syncOptions;
        _timeProvider = timeProvider;
    }

    public async Task<Result<Unit>> HandleAsync(DeleteProjectCommand command, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await _queries.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (!string.Equals(command.ConfirmKey!.Trim(), project.ExternalKey, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["confirmKey"] = ["mismatch"] });
        }

        // A run that died long ago must not keep the project from being deleted (the same rule as for starting a run).
        var now = _timeProvider.GetUtcNow();
        await _runs.FailStaleAsync(project.Id, now - TimeSpan.FromMinutes(_syncOptions.Value.StaleRunMinutes), now, ct);
        if (await _runs.HasActiveAsync(project.Id, ct))
        {
            return Error.Conflict(SyncErrors.AlreadyRunningCode);
        }

        var issueCount = await _projects.DeleteWithDataAsync(project.Id, ct);

        _audit.Record(new AuditRecord(
            AuditActions.ProjectDeleted,
            project.Id,
            "project",
            project.Id.ToString(),
            new Dictionary<string, object?> { ["externalKey"] = project.ExternalKey, ["issueCount"] = issueCount }));

        return Unit.Value;
    }
}
