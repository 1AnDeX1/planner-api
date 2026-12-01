using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Engines;

namespace Planner.Application.Features.Analytics;

/// <summary>How much data a statistic needs before it is shown, and the width of "close enough". Fixed by the plan, not configurable.</summary>
public static class AnalyticsRules
{
    /// <summary>Fewer samples than this and a personal or a per-group number is not shown (it would say too little and too much).</summary>
    public const int MinSamples = 5;

    /// <summary>An actual time is "within the factor" of an estimate when it is between estimate / 1.5 and estimate × 1.5.</summary>
    public const decimal Factor = 1.5m;

    /// <summary>The fewest different people (or authors) behind a number that is shown for a group, whatever the project's setting.</summary>
    public const int MinGroupFloor = 3;

    /// <summary>The group size below which nothing is shown: the project's <c>kMinGroup</c>, never below the floor.</summary>
    public static int GroupSize(int kMinGroup) => Math.Max(MinGroupFloor, kMinGroup);

    /// <summary>A systematic underestimation (plan 14, 6.4): at least this many issues, ...</summary>
    public const int UnderestimationMinIssues = 10;

    /// <summary>... a median of actual / estimate at least this, ...</summary>
    public const double UnderestimationMedianRatio = 1.2;

    /// <summary>... and at least this share of the issues over their estimate.</summary>
    public const double UnderestimationOverrunShare = 0.6;

    public static bool IsSystematicUnderestimation(int issueCount, double? medianRatio, int overrunCount)
        => issueCount >= UnderestimationMinIssues
           && medianRatio >= UnderestimationMedianRatio
           && (double)overrunCount / issueCount >= UnderestimationOverrunShare;
}

public enum AccuracyStatus
{
    /// <summary>The user has not confirmed a tracker account (only for the estimates).</summary>
    NotLinked,

    /// <summary>Fewer than <see cref="AnalyticsRules.MinSamples"/> samples.</summary>
    InsufficientData,

    Ok,
}

/// <summary>The retrospective on the user's own issues: actual active time against the estimate on the issue.</summary>
public sealed record AccuracyEstimatesDto(
    AccuracyStatus Status,
    int? IssueCount,
    double? MedianActualToEstimate,
    double? WithinFactorShare,
    double? OverrunShare);

/// <summary>The user's own forecasts that have a known actual time (the logged time of the linked issue), and how many linked ones will not get one (<c>UnavailableCount</c>).</summary>
public sealed record AccuracyForecastsDto(
    AccuracyStatus Status,
    int? Count,
    double? WithinRangeShare,
    double NominalCoverage,
    double? MedianActualToP50,
    int UnavailableCount);

/// <summary>One of the caller's own forecasts against its actual time: a point of their calibration chart.</summary>
public sealed record AccuracyPointDto(int P15Minutes, int P50Minutes, int P85Minutes, int ActualEffortMinutes);

/// <summary>
/// The personal profile of accuracy. Seen by its owner only. <c>Points</c> are the forecasts behind <c>Forecasts</c> one by one, the oldest
/// first, for a calibration chart; empty while that part is <c>insufficientData</c>.
/// </summary>
public sealed record AccuracyProfileDto(
    Guid ProjectId,
    int MinSamples,
    decimal Factor,
    AccuracyEstimatesDto Estimates,
    AccuracyForecastsDto Forecasts,
    IReadOnlyList<AccuracyPointDto> Points);

/// <summary>
/// The profile of the caller. There is no way to ask for anybody else's: the query holds the project and nothing more, and the user is read
/// from the token here and put into the SQL as a predicate (rule 7 of the project: checked in the handler and in the query).
/// </summary>
public sealed record GetMyAccuracyQuery(Guid? ProjectId) : IQuery<AccuracyProfileDto>;

public sealed class GetMyAccuracyValidator : AbstractValidator<GetMyAccuracyQuery>
{
    public GetMyAccuracyValidator()
    {
        RuleFor(x => x.ProjectId).Must(id => id is not null && id != Guid.Empty).WithErrorCode("required");
    }
}

public sealed class GetMyAccuracyHandler : IQueryHandler<GetMyAccuracyQuery, AccuracyProfileDto>
{
    private readonly IProjectAccess _access;
    private readonly ICurrentUser _currentUser;
    private readonly IAccuracyQueries _queries;

    public GetMyAccuracyHandler(IProjectAccess access, ICurrentUser currentUser, IAccuracyQueries queries)
    {
        _access = access;
        _currentUser = currentUser;
        _queries = queries;
    }

    public async Task<Result<AccuracyProfileDto>> HandleAsync(GetMyAccuracyQuery query, CancellationToken ct)
    {
        var projectId = query.ProjectId!.Value;
        var member = await _access.RequireMemberAsync(projectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        // The caller, from the token. A team lead is a caller like any other: they get their own numbers.
        var userId = _currentUser.RequireUserId();

        var estimates = await EstimatesAsync(projectId, userId, ct);
        var forecasts = await ForecastsAsync(projectId, userId, ct);

        return new AccuracyProfileDto(
            projectId,
            AnalyticsRules.MinSamples,
            AnalyticsRules.Factor,
            estimates,
            forecasts,
            forecasts.Status == AccuracyStatus.Ok ? await _queries.GetOwnForecastPointsAsync(projectId, userId, ct) : []);
    }

    private async Task<AccuracyEstimatesDto> EstimatesAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        if (!await _queries.HasTrackerLinkAsync(projectId, userId, ct))
        {
            return new AccuracyEstimatesDto(AccuracyStatus.NotLinked, null, null, null, null);
        }

        var sample = await _queries.GetOwnEstimatesAsync(projectId, userId, AnalyticsRules.Factor, ct);
        return sample.IssueCount < AnalyticsRules.MinSamples
            ? new AccuracyEstimatesDto(AccuracyStatus.InsufficientData, null, null, null, null)
            : new AccuracyEstimatesDto(
                AccuracyStatus.Ok,
                sample.IssueCount,
                sample.MedianActualToEstimate,
                (double)sample.WithinFactorCount / sample.IssueCount,
                (double)sample.OverrunCount / sample.IssueCount);
    }

    private async Task<AccuracyForecastsDto> ForecastsAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        var sample = await _queries.GetOwnForecastsAsync(projectId, userId, ct);
        return sample.Count < AnalyticsRules.MinSamples
            ? new AccuracyForecastsDto(AccuracyStatus.InsufficientData, null, null, ClusterForecastEngine.NominalCoverage, null, sample.UnavailableCount)
            : new AccuracyForecastsDto(
                AccuracyStatus.Ok,
                sample.Count,
                (double)sample.WithinRangeCount / sample.Count,
                ClusterForecastEngine.NominalCoverage,
                sample.MedianActualToP50,
                sample.UnavailableCount);
    }
}
