using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

public sealed record GetSyncScheduleQuery(Guid ProjectId) : IQuery<SyncScheduleDto>;

/// <summary>The schedule of a project and how its imports go, for its team lead.</summary>
public sealed class GetSyncScheduleHandler : IQueryHandler<GetSyncScheduleQuery, SyncScheduleDto>
{
    private readonly IProjectAccess _access;
    private readonly ISyncScheduleQueries _schedules;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;

    public GetSyncScheduleHandler(
        IProjectAccess access,
        ISyncScheduleQueries schedules,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider)
    {
        _access = access;
        _schedules = schedules;
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<Result<SyncScheduleDto>> HandleAsync(GetSyncScheduleQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await _schedules.GetAsync(query.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var now = _timeProvider.GetUtcNow();
        var history = await _schedules.GetImportHistoryAsync(query.ProjectId, SyncSchedule.WeekStart(now), ct);
        return SyncScheduleView.Create(project, history, _options.Value.IncrementalEnabled, now);
    }
}
