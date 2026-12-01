using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Overview;

/// <summary>Whether the history is enough: <c>Sufficient</c> when at least one issue type has <c>nMin</c> usable issues or more.</summary>
public sealed record OverviewDataDto(ReadinessDto Readiness, bool Sufficient);

/// <summary>
/// The caller's own forecasts. <c>WithFact</c> are those with a range and a known actual time, <c>WithinRange</c> the ones among them whose
/// time is inside [P15, P85]; <c>WaitingForFact</c> are linked and may still get a time (those that never will are not counted).
/// <c>Recent</c> are the latest five, the newest first.
/// </summary>
public sealed record OverviewForecastsDto(
    int Total,
    int WithFact,
    int WithinRange,
    int WaitingForFact,
    IReadOnlyList<ForecastListItemDto> Recent);

public sealed record OverviewSprintPlanDto(Guid Id, string Name, int TaskCount, DateTimeOffset UpdatedAt);

/// <summary>The caller's own sprint plans; <c>Latest</c> is the one changed last.</summary>
public sealed record OverviewSprintPlansDto(int Count, OverviewSprintPlanDto? Latest);

public sealed record OverviewTypeDto(string Type, int EligibleCount, bool Forecastable);

/// <summary>The history by issue type in short: counts of usable issues only.</summary>
public sealed record OverviewCoverageDto(int TypeCount, int ForecastableTypeCount, IReadOnlyList<OverviewTypeDto> Types);

/// <summary>The first page of a project. <c>Coverage</c> is null for a developer.</summary>
public sealed record ProjectOverviewDto(
    Guid ProjectId,
    OverviewDataDto Data,
    SyncScheduleDto Sync,
    OverviewForecastsDto Forecasts,
    OverviewSprintPlansDto SprintPlans,
    OverviewCoverageDto? Coverage);

public sealed record GetProjectOverviewQuery(Guid ProjectId) : IQuery<ProjectOverviewDto>;

/// <summary>
/// What a member sees first: the state of the data and of the synchronization, which belong to the project, and their own forecasts and
/// sprint plans. Nothing of another user is read: both are asked for by the user of the token.
/// </summary>
public sealed class GetProjectOverviewHandler : IQueryHandler<GetProjectOverviewQuery, ProjectOverviewDto>
{
    public const int RecentForecasts = 5;

    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IProjectReadinessProvider _readiness;
    private readonly ProjectDtoFactory _dtos;
    private readonly IFacetsQueries _facets;
    private readonly ISyncScheduleQueries _schedules;
    private readonly IPredictionQueries _predictions;
    private readonly ISprintPlanQueries _plans;
    private readonly IOptions<SyncOptions> _syncOptions;
    private readonly TimeProvider _timeProvider;

    public GetProjectOverviewHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IProjectReadinessProvider readiness,
        ProjectDtoFactory dtos,
        IFacetsQueries facets,
        ISyncScheduleQueries schedules,
        IPredictionQueries predictions,
        ISprintPlanQueries plans,
        IOptions<SyncOptions> syncOptions,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _readiness = readiness;
        _dtos = dtos;
        _facets = facets;
        _schedules = schedules;
        _predictions = predictions;
        _plans = plans;
        _syncOptions = syncOptions;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ProjectOverviewDto>> HandleAsync(GetProjectOverviewQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var projectId = query.ProjectId;
        var userId = member.Value.UserId;
        var scheduled = await _schedules.GetAsync(projectId, ct);
        if (scheduled is null)
        {
            return Error.NotFound("project.not_found");
        }

        var nMin = (await _projects.GetForecastParametersAsync(projectId, ct)).NMin;
        var readiness = _dtos.CreateReadiness(await _readiness.GetEligibleAsync(projectId, ct), nMin);
        var types = (await _facets.GetTypesAsync(projectId, ct))
            .Select(type => new OverviewTypeDto(type.Value, type.Count, type.Count >= nMin))
            .ToList();
        var forecastable = types.Count(type => type.Forecastable);

        var now = _timeProvider.GetUtcNow();
        var history = await _schedules.GetImportHistoryAsync(projectId, SyncSchedule.WeekStart(now), ct);

        var recent = await _predictions.ListAsync(projectId, userId, 1, RecentForecasts, ct);
        var linked = await _predictions.ListOwnLinkedAsync(projectId, userId, ct);
        var outcomes = linked
            .Select(row => Prediction.IsWithinRange(row.Status, row.P15Minutes, row.P85Minutes, row.ActualEffortMinutes))
            .Where(within => within is not null)
            .ToList();

        var plans = await _plans.ListAsync(projectId, userId, 1, 1, ct);
        var latest = plans.Items.Count > 0 ? plans.Items[0] : null;

        return new ProjectOverviewDto(
            projectId,
            new OverviewDataDto(readiness, forecastable > 0),
            SyncScheduleView.Create(scheduled, history, _syncOptions.Value.IncrementalEnabled, now),
            new OverviewForecastsDto(
                recent.TotalCount,
                outcomes.Count,
                outcomes.Count(within => within == true),
                linked.Count(row => row.ActualStatus == ActualStatus.Pending),
                recent.Items),
            new OverviewSprintPlansDto(
                plans.TotalCount,
                latest is null ? null : new OverviewSprintPlanDto(latest.Id, latest.Name, latest.ForecastIds.Count, latest.UpdatedAt)),
            member.Value.Role == ProjectRole.TeamLead ? new OverviewCoverageDto(types.Count, forecastable, types) : null);
    }
}
