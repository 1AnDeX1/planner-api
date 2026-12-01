using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Features.Analytics;

/// <summary>
/// The times of the usable issues of a type, in whole minutes. <c>Hidden</c>: fewer than <c>minPeople</c> different people worked on them.
/// All numbers are null when hidden and when the type has no usable issue.
/// </summary>
public sealed record TimeSpreadDto(
    bool Hidden,
    AnalyticsHiddenReason? HiddenReason,
    int? MedianMinutes,
    int? LowerQuartileMinutes,
    int? UpperQuartileMinutes,
    int? InterquartileRangeMinutes);

/// <summary>The share of all forecasts of a type that were refused for one reason.</summary>
public sealed record RefusalReasonDto(AbstainReason Reason, double Share);

/// <summary>
/// What became of the forecasts of a type. <c>Hidden</c>: made by fewer than <c>minPeople</c> different authors, so nothing is told, not
/// even how many. Without any forecast: a count of zero, no shares and no reasons.
/// </summary>
public sealed record RefusalsDto(
    bool Hidden,
    AnalyticsHiddenReason? HiddenReason,
    int? ForecastCount,
    double? RefusedShare,
    IReadOnlyList<RefusalReasonDto> Reasons);

/// <summary>
/// How much data one issue type has. <c>EligibleCount</c> is the number the forecast form already shows to every member.
/// </summary>
public sealed record TypeCoverageDto(string Type, int EligibleCount, TimeSpreadDto Time, RefusalsDto Forecasts);

public sealed record DataCoverageDto(AnalyticsStatus Status, int MinPeople, IReadOnlyList<TypeCoverageDto> Types);

public sealed record GetDataCoverageAnalyticsQuery(Guid ProjectId) : IQuery<DataCoverageDto>;

/// <summary>
/// For a team lead: which types have enough history and how often their forecasts are refused. No person, no issue and no forecast is
/// named; a type that only a hidden group of forecasts knows about is not listed at all.
/// </summary>
public sealed class GetDataCoverageAnalyticsHandler : IQueryHandler<GetDataCoverageAnalyticsQuery, DataCoverageDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IAccuracyQueries _queries;

    public GetDataCoverageAnalyticsHandler(IProjectAccess access, IProjectQueries projects, IAccuracyQueries queries)
    {
        _access = access;
        _projects = projects;
        _queries = queries;
    }

    public async Task<Result<DataCoverageDto>> HandleAsync(GetDataCoverageAnalyticsQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var minPeople = AnalyticsRules.GroupSize((await _projects.GetForecastParametersAsync(query.ProjectId, ct)).KMinGroup);
        var issues = (await _queries.GetIssueTimesAsync(query.ProjectId, ct))
            .ToLookup(issue => issue.IssueType, StringComparer.Ordinal);
        var forecasts = (await _queries.GetForecastOutcomesAsync(query.ProjectId, ct))
            .Where(forecast => !string.IsNullOrEmpty(forecast.IssueType))
            .ToLookup(forecast => forecast.IssueType!, StringComparer.Ordinal);

        var names = issues.Select(group => group.Key)
            .Concat(forecasts.Where(group => AuthorsOf(group) >= minPeople).Select(group => group.Key))
            .Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.Ordinal);

        var types = names
            .Select(name => new TypeCoverageDto(
                name,
                issues[name].Count(),
                Spread(issues[name].ToList(), minPeople),
                Refusals(forecasts[name].ToList(), minPeople)))
            .OrderByDescending(type => type.EligibleCount)
            .ThenBy(type => type.Type, StringComparer.Ordinal)
            .ToList();

        return new DataCoverageDto(types.Count == 0 ? AnalyticsStatus.NoData : AnalyticsStatus.Ok, minPeople, types);
    }

    private static int AuthorsOf(IEnumerable<ForecastOutcome> forecasts)
        => forecasts.Where(forecast => forecast.AuthorId is not null).Select(forecast => forecast.AuthorId).Distinct().Count();

    private static TimeSpreadDto Spread(List<IssueTime> issues, int minPeople)
    {
        if (issues.Count == 0)
        {
            return new TimeSpreadDto(false, null, null, null, null, null);
        }

        var people = issues.Where(issue => issue.PersonId is not null).Select(issue => issue.PersonId).Distinct().Count();
        if (people < minPeople)
        {
            return new TimeSpreadDto(true, AnalyticsHiddenReason.SmallGroup, null, null, null, null);
        }

        var (lower, median, upper) = AnalyticsMath.Quartiles(issues.Select(issue => issue.TargetMinutes));
        return new TimeSpreadDto(false, null, median, lower, upper, upper - lower);
    }

    private static RefusalsDto Refusals(List<ForecastOutcome> forecasts, int minPeople)
    {
        if (forecasts.Count == 0)
        {
            return new RefusalsDto(false, null, 0, null, []);
        }

        if (AuthorsOf(forecasts) < minPeople)
        {
            return new RefusalsDto(true, AnalyticsHiddenReason.SmallGroup, null, null, []);
        }

        var refused = forecasts.Where(forecast => forecast.Status == ForecastStatus.Abstained).ToList();
        return new RefusalsDto(
            false,
            null,
            forecasts.Count,
            (double)refused.Count / forecasts.Count,
            [.. AnalyticsMath.RefusalReasons.Select(reason =>
                new RefusalReasonDto(reason, (double)refused.Count(forecast => forecast.Reason == reason) / forecasts.Count))]);
    }
}
