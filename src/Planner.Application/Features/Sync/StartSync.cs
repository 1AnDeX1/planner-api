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
public sealed class StartSyncHandler : ICommandHandler<StartSyncCommand, StartSyncResult>
{
    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly ISyncRunRepository _runs;
    private readonly IAuditLog _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly SyncRunDispatcher _dispatcher;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;

    public StartSyncHandler(
        IProjectAccess access,
        IProjectRepository projects,
        ISyncRunRepository runs,
        IAuditLog audit,
        IUnitOfWork unitOfWork,
        SyncRunDispatcher dispatcher,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _runs = runs;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _dispatcher = dispatcher;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<Result<StartSyncResult>> HandleAsync(StartSyncCommand command, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        if (!SyncKinds.TryParse(command.Kind, out var kind))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["kind"] = ["invalid"] });
        }

        var project = await _projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (kind == SyncKind.Incremental && project.LastFullSyncAt is null)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["kind"] = ["full_required"] });
        }

        var now = _timeProvider.GetUtcNow();
        await _runs.FailStaleAsync(project.Id, now - TimeSpan.FromMinutes(_options.Value.StaleRunMinutes), now, ct);

        if (await _runs.HasActiveAsync(project.Id, ct))
        {
            return Error.Conflict(SyncErrors.AlreadyRunningCode);
        }

        var run = SyncRun.Queue(project.Id, kind, teamLead.Value.UserId, now);
        _runs.Add(run);
        _audit.Record(new AuditRecord(
            AuditActions.SyncRequested,
            project.Id,
            "sync_run",
            run.Id.ToString(),
            new Dictionary<string, object?> { ["kind"] = command.Kind }));

        _unitOfWork.OnCommitted(token => _dispatcher.DispatchAsync(run.Id, token));
        return new StartSyncResult(run.Id);
    }
}
