using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Engines;

namespace Planner.Application.Features.Analytics;

/// <summary>The accuracy of one issue type. A <c>Hidden</c> type has every number null, the count too.</summary>
public sealed record TypeAccuracyDto(
    string Type,
    bool Hidden,
    AnalyticsHiddenReason? HiddenReason,
    bool LowData,
    int? ForecastCount,
    double? WithinRangeShare,
    double? MedianActualToP50);

/// <summary>
/// The accuracy of the forecasts by issue type, over the same forecasts as the calibration (the months the trust page shows).
/// <c>Hidden</c> as the status means that not one type may be shown.
/// </summary>
public sealed record TypeAnalyticsDto(
    AnalyticsStatus Status,
    AnalyticsHiddenReason? HiddenReason,
    int MinAuthors,
    double NominalCoverage,
    bool ExcludesHiddenMonths,
    int HiddenMonthCount,
    IReadOnlyList<TypeAccuracyDto> Types);

public sealed record GetTypeAnalyticsQuery(Guid ProjectId) : IQuery<TypeAnalyticsDto>;

/// <summary>The same page for every member. No total is given, and no type that is too small can be got by subtraction from the calibration.</summary>
public sealed class GetTypeAnalyticsHandler : IQueryHandler<GetTypeAnalyticsQuery, TypeAnalyticsDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IAccuracyQueries _queries;

    public GetTypeAnalyticsHandler(IProjectAccess access, IProjectQueries projects, IAccuracyQueries queries)
    {
        _access = access;
        _projects = projects;
        _queries = queries;
    }

    public async Task<Result<TypeAnalyticsDto>> HandleAsync(GetTypeAnalyticsQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var minAuthors = AnalyticsRules.GroupSize((await _projects.GetForecastParametersAsync(query.ProjectId, ct)).KMinGroup);
        var all = await _queries.GetResolvedForecastsAsync(query.ProjectId, ct);
        var published = AnalyticsMath.ShownMonths(all, minAuthors);

        var types = AnalyticsMath.ByType(published.Rows, minAuthors).Select(ToDto).ToList();
        var status = all.Count == 0 ? AnalyticsStatus.NoData
            : types.Any(type => !type.Hidden) ? AnalyticsStatus.Ok
            : AnalyticsStatus.Hidden;

        return new TypeAnalyticsDto(
            status,
            status == AnalyticsStatus.Hidden ? AnalyticsHiddenReason.SmallGroup : null,
            minAuthors,
            ClusterForecastEngine.NominalCoverage,
            published.HiddenMonthCount > 0,
            published.HiddenMonthCount,
            types);
    }

    private static TypeAccuracyDto ToDto(TypeForecasts type)
    {
        if (type.Hidden)
        {
            return new TypeAccuracyDto(type.Type, true, AnalyticsHiddenReason.SmallGroup, false, null, null, null);
        }

        var numbers = AnalyticsMath.Numbers(type.Rows);
        return new TypeAccuracyDto(
            type.Type,
            false,
            null,
            numbers.Count < AnalyticsRules.MinSamples,
            numbers.Count,
            numbers.WithinRangeShare,
            numbers.MedianActualToP50);
    }
}
