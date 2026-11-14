using FluentValidation;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary><paramref name="Kind"/> is <c>full</c>, <c>incremental</c> or <c>recompute</c>.</summary>
public sealed record StartSyncCommand(Guid ProjectId, string? Kind) : ICommand<StartSyncResult>;

public sealed class StartSyncValidator : AbstractValidator<StartSyncCommand>
{
    public StartSyncValidator()
    {
        RuleFor(x => x.Kind)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(kind => SyncKinds.TryParse(kind, out _)).WithErrorCode("invalid");
    }
}

/// <summary>
/// Queues a run for a team lead: one active run per project. The job is handed to the job server after the commit,
/// so that it never starts before its row exists.
/// </summary>
public sealed class StartSyncHandler(
    IProjectAccess access,
    IProjectRepository projects,
    ISyncRunRepository runs,
    IAuditLog audit,
    IUnitOfWork unitOfWork,
    SyncRunDispatcher dispatcher,
    IOptions<SyncOptions> options,
    TimeProvider timeProvider) : ICommandHandler<StartSyncCommand, StartSyncResult>
{
    public async Task<Result<StartSyncResult>> HandleAsync(StartSyncCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        if (!SyncKinds.TryParse(command.Kind, out var kind))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["kind"] = ["invalid"] });
        }

        var project = await projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (kind == SyncKind.Incremental && project.LastFullSyncAt is null)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["kind"] = ["full_required"] });
        }

        var now = timeProvider.GetUtcNow();
        await runs.FailStaleAsync(project.Id, now - TimeSpan.FromMinutes(options.Value.StaleRunMinutes), now, ct);

        if (await runs.HasActiveAsync(project.Id, ct))
        {
            return Error.Conflict(SyncErrors.AlreadyRunningCode);
        }

        var run = SyncRun.Queue(project.Id, kind, teamLead.Value.UserId, now);
        runs.Add(run);
        audit.Record(new AuditRecord(
            AuditActions.SyncRequested,
            project.Id,
            "sync_run",
            run.Id.ToString(),
            new Dictionary<string, object?> { ["kind"] = command.Kind }));

        unitOfWork.OnCommitted(token => dispatcher.DispatchAsync(run.Id, token));
        return new StartSyncResult(run.Id);
    }
}
