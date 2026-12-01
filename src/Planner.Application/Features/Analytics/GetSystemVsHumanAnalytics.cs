using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;

namespace Planner.Application.Features.Analytics;

/// <summary>
/// The system against the human estimate on completed issues. <c>SampleSize</c> issues were taken, <c>N</c> of them got a forecast and are
/// compared, <c>Refused</c> did not. A relative error is |predicted − actual| / actual (the median over the compared issues);
/// <c>SystemCloserShare</c> is the share of them where P50 is strictly closer to the actual time than the estimate.
/// <c>insufficientData</c>: fewer than <c>minSamples</c> compared issues (the three numbers are null).
/// <c>hidden</c>: fewer than <c>minPeople</c> different people worked on them (every number is null).
/// </summary>
public sealed record SystemVsHumanDto(
    AnalyticsStatus Status,
    AnalyticsHiddenReason? HiddenReason,
    int MinSamples,
    int MinPeople,
    int? SampleSize,
    int? N,
    int? Refused,
    double? SystemMedianRelativeError,
    double? HumanMedianRelativeError,
    double? SystemCloserShare);

public sealed record GetSystemVsHumanAnalyticsQuery(Guid ProjectId) : IQuery<SystemVsHumanDto>;

/// <summary>
/// A backtest over the latest <see cref="SampleLimit"/> completed issues whose actual time is a worklog and that have an original estimate
/// above zero (an issue whose target is its estimate would compare the estimate with itself). Like the historical coverage of the trust
/// page it uses the present model and the features at creation, with analogs completed before each issue. It speaks of issues, never of
/// people. Team leads only, like the estimation analytics: it tells how well the team estimates.
/// </summary>
public sealed class GetSystemVsHumanAnalyticsHandler : IQueryHandler<GetSystemVsHumanAnalyticsQuery, SystemVsHumanDto>
{
    public const int SampleLimit = 200;

    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IAccuracyQueries _queries;
    private readonly IHistoryProvider _history;
    private readonly IForecastModelProvider _models;
    private readonly IForecastEngine _engine;
    private readonly TimeProvider _timeProvider;

    public GetSystemVsHumanAnalyticsHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IAccuracyQueries queries,
        IHistoryProvider history,
        IForecastModelProvider models,
        IForecastEngine engine,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _queries = queries;
        _history = history;
        _models = models;
        _engine = engine;
        _timeProvider = timeProvider;
    }

    public async Task<Result<SystemVsHumanDto>> HandleAsync(GetSystemVsHumanAnalyticsQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var parameters = await _projects.GetForecastParametersAsync(query.ProjectId, ct);
        var minPeople = AnalyticsRules.GroupSize(parameters.KMinGroup);
        var history = await _history.GetAsync(query.ProjectId, FeatureVariant.Creation, ct);

        var targets = history.Issues
            .Where(issue => !string.IsNullOrEmpty(issue.IssueType)
                            && issue.TargetSource == TargetSource.Worklog
                            && issue.OriginalEstimateMinutes > 0)
            .OrderByDescending(issue => issue.CompletedAt)
            .ThenBy(issue => issue.Key, StringComparer.Ordinal)
            .ThenBy(issue => issue.Id)
            .Take(SampleLimit)
            .ToList();

        var compared = new List<(HistoricalIssue Issue, int P50)>();
        var refused = 0;
        if (targets.Count >= AnalyticsRules.MinSamples)
        {
            var model = await _models.GetAsync(history, parameters, parameters.TextMode, _timeProvider.GetUtcNow(), ct);
            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();

                var forecast = HistoricalForecast.Of(_engine, model, parameters, target);
                if (forecast.Status == ForecastStatus.Ok)
                {
                    compared.Add((target, forecast.P50Minutes!.Value));
                }
                else
                {
                    refused++;
                }
            }
        }

        if (compared.Count < AnalyticsRules.MinSamples)
        {
            return Answer(AnalyticsStatus.InsufficientData, null, minPeople, targets.Count, compared.Count, refused);
        }

        var people = await _queries.CountPrimaryPersonsAsync(query.ProjectId, [.. compared.Select(pair => pair.Issue.Id)], ct);
        if (people < minPeople)
        {
            return Answer(AnalyticsStatus.Hidden, AnalyticsHiddenReason.SmallGroup, minPeople, null, null, null);
        }

        return Answer(AnalyticsStatus.Ok, null, minPeople, targets.Count, compared.Count, refused) with
        {
            SystemMedianRelativeError = AnalyticsMath.Median(
                compared.Select(pair => AnalyticsMath.RelativeError(pair.P50, pair.Issue.TargetMinutes))),
            HumanMedianRelativeError = AnalyticsMath.Median(
                compared.Select(pair => AnalyticsMath.RelativeError(pair.Issue.OriginalEstimateMinutes!.Value, pair.Issue.TargetMinutes))),
            SystemCloserShare = (double)compared.Count(pair =>
                Math.Abs((long)pair.P50 - pair.Issue.TargetMinutes) < Math.Abs((long)pair.Issue.OriginalEstimateMinutes!.Value - pair.Issue.TargetMinutes))
                / compared.Count,
        };
    }

    private static SystemVsHumanDto Answer(
        AnalyticsStatus status,
        AnalyticsHiddenReason? reason,
        int minPeople,
        int? sampleSize,
        int? n,
        int? refused)
        => new(status, reason, AnalyticsRules.MinSamples, minPeople, sampleSize, n, refused, null, null, null);
}
