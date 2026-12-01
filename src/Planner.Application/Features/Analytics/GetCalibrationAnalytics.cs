using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Engines;

namespace Planner.Application.Features.Analytics;

/// <summary>
/// How the actual times compare with the medians of the forecasts, for the whole project. Made of the months the trust page shows only
/// (<c>ExcludesHiddenGroups</c>, <c>HiddenMonthCount</c>). <c>MedianActualToP50</c> above 1 means the tasks took longer than forecast.
/// A page that is <c>hidden</c> has every number null and no buckets.
/// </summary>
public sealed record CalibrationDto(
    AnalyticsStatus Status,
    AnalyticsHiddenReason? HiddenReason,
    int MinAuthors,
    double NominalCoverage,
    int? ForecastCount,
    bool LowData,
    double? WithinRangeShare,
    double? MedianActualToP50,
    bool ExcludesHiddenGroups,
    int HiddenMonthCount,
    IReadOnlyList<CalibrationBucketDto> Buckets);

public sealed record GetCalibrationAnalyticsQuery(Guid ProjectId) : IQuery<CalibrationDto>;

/// <summary>The same page for every member; it names nobody, no issue and no forecast.</summary>
public sealed class GetCalibrationAnalyticsHandler : IQueryHandler<GetCalibrationAnalyticsQuery, CalibrationDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IAccuracyQueries _queries;

    public GetCalibrationAnalyticsHandler(IProjectAccess access, IProjectQueries projects, IAccuracyQueries queries)
    {
        _access = access;
        _projects = projects;
        _queries = queries;
    }

    public async Task<Result<CalibrationDto>> HandleAsync(GetCalibrationAnalyticsQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var minAuthors = AnalyticsRules.GroupSize((await _projects.GetForecastParametersAsync(query.ProjectId, ct)).KMinGroup);
        var all = await _queries.GetResolvedForecastsAsync(query.ProjectId, ct);
        var published = AnalyticsMath.ShownMonths(all, minAuthors);
        var excludes = published.HiddenMonthCount > 0;

        if (published.Rows.Count == 0)
        {
            var hidden = all.Count > 0;
            return new CalibrationDto(
                hidden ? AnalyticsStatus.Hidden : AnalyticsStatus.NoData,
                hidden ? AnalyticsHiddenReason.SmallGroup : null,
                minAuthors,
                ClusterForecastEngine.NominalCoverage,
                hidden ? null : 0,
                false,
                null,
                null,
                excludes,
                published.HiddenMonthCount,
                []);
        }

        var numbers = AnalyticsMath.Numbers(published.Rows);
        return new CalibrationDto(
            AnalyticsStatus.Ok,
            null,
            minAuthors,
            ClusterForecastEngine.NominalCoverage,
            numbers.Count,
            numbers.Count < AnalyticsRules.MinSamples,
            numbers.WithinRangeShare,
            numbers.MedianActualToP50,
            excludes,
            published.HiddenMonthCount,
            AnalyticsMath.Histogram(published.Rows));
    }
}
