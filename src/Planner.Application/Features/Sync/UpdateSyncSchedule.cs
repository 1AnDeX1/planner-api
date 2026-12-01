using FluentValidation;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary><paramref name="AutoSyncMode"/> is <c>off</c>, <c>hourly</c>, <c>every6h</c> or <c>daily</c>.</summary>
public sealed record UpdateSyncScheduleCommand(Guid ProjectId, string? AutoSyncMode) : ICommand<SyncScheduleDto>;

public sealed class UpdateSyncScheduleValidator : AbstractValidator<UpdateSyncScheduleCommand>
{
    public UpdateSyncScheduleValidator()
    {
        RuleFor(x => x.AutoSyncMode)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(mode => AutoSyncModes.TryParse(mode, out _)).WithErrorCode("invalid");
    }
}

/// <summary>
/// Sets how often the schedule imports a project. Team leads only. No change means no audit entry. Nothing is started here: the next tick
/// of the job does it. The change is visible in the journal of the project.
/// </summary>
public sealed class UpdateSyncScheduleHandler : ICommandHandler<UpdateSyncScheduleCommand, SyncScheduleDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly ISyncScheduleQueries _schedules;
    private readonly IAuditLog _audit;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;

    public UpdateSyncScheduleHandler(
        IProjectAccess access,
        IProjectRepository projects,
        ISyncScheduleQueries schedules,
        IAuditLog audit,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _schedules = schedules;
        _audit = audit;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<Result<SyncScheduleDto>> HandleAsync(UpdateSyncScheduleCommand command, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        if (!AutoSyncModes.TryParse(command.AutoSyncMode, out var mode))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["autoSyncMode"] = ["invalid"] });
        }

        var project = await _projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var now = _timeProvider.GetUtcNow();
        var before = project.AutoSyncMode;
        if (project.ChangeAutoSyncMode(mode, now))
        {
            _audit.Record(new AuditRecord(
                AuditActions.SyncScheduleChanged,
                project.Id,
                "project",
                project.Id.ToString(),
                new Dictionary<string, object?> { ["from"] = AutoSyncModes.Name(before), ["to"] = AutoSyncModes.Name(mode) }));
        }

        // The history is read from the database; the mode is the new one, which is saved when the command ends.
        var history = await _schedules.GetImportHistoryAsync(project.Id, SyncSchedule.WeekStart(now), ct);
        var scheduled = new ScheduledProject(project.Id, project.AutoSyncMode, project.LastFullSyncAt is not null, project.ArchivedAt is not null);
        return SyncScheduleView.Create(scheduled, history, _options.Value.IncrementalEnabled, now);
    }
}
