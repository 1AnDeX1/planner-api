using FluentValidation;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Features.Analytics;

/// <summary>
/// One row of the trust page. A <c>Hidden</c> group has every number <c>null</c> (the counts too: that a group is small is itself
/// something the page must not tell). <c>LowData</c> means few forecasts: the numbers are shown but should be read with care.
/// </summary>
public sealed record TrustGroupDto(
    int? ForecastCount,
    int? AuthorCount,
    bool Hidden,
    bool LowData,
    double? WithinRangeShare,
    double? MedianActualToP50);

public sealed record TrustMonthDto(
    string Month,
    int? ForecastCount,
    int? AuthorCount,
    bool Hidden,
    bool LowData,
    double? WithinRangeShare,
    double? MedianActualToP50);

/// <summary>
/// "Can I trust it": how often the range held, for the whole project, without a name, a key or a user id anywhere.
/// <c>Overall</c> is made of the shown months only: the forecasts of a hidden month are not in it, so that <c>overall − Σ shown months</c>
/// is zero and says nothing about a hidden one. <c>OverallExcludesHiddenGroups</c> tells that some were left out and
/// <c>HiddenGroupCount</c> how many months were hidden.
/// </summary>
public sealed record TrustDto(
    double NominalCoverage,
    int MinAuthors,
    int WindowMonths,
    TrustGroupDto Overall,
    bool OverallExcludesHiddenGroups,
    int HiddenGroupCount,
    IReadOnlyList<TrustMonthDto> Months,
    HistoricalCoverageDto HistoricalCoverage);

/// <param name="Months">How many calendar months back, the current one included: 1 to 24; 6 when not given.</param>
public sealed record GetTrustQuery(Guid ProjectId, int? Months) : IQuery<TrustDto>;

public sealed class GetTrustValidator : AbstractValidator<GetTrustQuery>
{
    public const int DefaultMonths = 6;
    public const int MaxMonths = 24;

    public GetTrustValidator()
    {
        RuleFor(x => x.Months).InclusiveBetween(1, MaxMonths).WithErrorCode("out_of_range").When(x => x.Months is not null);
    }
}

/// <summary>
/// The same page for every member. A group of forecasts is shown only when it comes from at least <c>max(3, kMinGroup)</c> different
/// authors; otherwise everything numeric in it is withheld. The raw counts arrive from the query and stop here.
/// </summary>
public sealed class GetTrustHandler : IQueryHandler<GetTrustQuery, TrustDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IAccuracyQueries _queries;
    private readonly TimeProvider _timeProvider;
    private readonly IHistoryProvider _history;
    private readonly HistoricalCoverageCalculator _coverage;

    public GetTrustHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IAccuracyQueries queries,
        TimeProvider timeProvider,
        IHistoryProvider history,
        HistoricalCoverageCalculator coverage)
    {
        _history = history;
        _coverage = coverage;
        _access = access;
        _projects = projects;
        _queries = queries;
        _timeProvider = timeProvider;
    }

    public async Task<Result<TrustDto>> HandleAsync(GetTrustQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var months = query.Months ?? GetTrustValidator.DefaultMonths;
        var parameters = await _projects.GetForecastParametersAsync(query.ProjectId, ct);
        var minAuthors = AnalyticsRules.GroupSize(parameters.KMinGroup);

        var now = _timeProvider.GetUtcNow();
        var from = FirstDayOfWindow(now, months);
        var rows = await _queries.GetTrustGroupsAsync(query.ProjectId, from, now, minAuthors, ct);

        // The query has already left the months below the bar out of the whole-window row; a row that still comes from too few authors
        // is hidden like any other group.
        var overall = rows.SingleOrDefault(row => row.Month is null) ?? new TrustGroupRow(null, 0, 0, 0, null);
        var monthly = rows
            .Where(row => row.Month is not null)
            .OrderBy(row => row.Month, StringComparer.Ordinal)
            .Select(row => ToMonth(row, minAuthors))
            .ToList();
        var hiddenCount = monthly.Count(month => month.Hidden);

        return new TrustDto(
            ClusterForecastEngine.NominalCoverage,
            minAuthors,
            months,
            ToGroup(overall, minAuthors),
            hiddenCount > 0,
            hiddenCount,
            monthly,
            // The card "check on recent issues" is the backtest of the default variant, the features at creation (plan 20).
            await _coverage.CalculateAsync(
                await _history.GetAsync(query.ProjectId, FeatureVariant.Creation, ct),
                FeatureVariant.Creation,
                parameters,
                now,
                ct));
    }

    /// <summary>The first instant of the oldest month of the window (UTC), the current month counting as the first of <paramref name="months"/>.</summary>
    public static DateTimeOffset FirstDayOfWindow(DateTimeOffset now, int months)
    {
        var utc = now.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-(months - 1));
    }

    private static TrustGroupDto ToGroup(TrustGroupRow row, int minAuthors)
        => row.ForecastCount == 0
            ? new TrustGroupDto(0, 0, false, true, null, null)
            : row.AuthorCount < minAuthors
                ? new TrustGroupDto(null, null, true, false, null, null)
                : new TrustGroupDto(
                    row.ForecastCount,
                    row.AuthorCount,
                    false,
                    row.ForecastCount < AnalyticsRules.MinSamples,
                    (double)row.WithinRangeCount / row.ForecastCount,
                    row.MedianActualToP50);

    private static TrustMonthDto ToMonth(TrustGroupRow row, int minAuthors)
    {
        var group = ToGroup(row, minAuthors);
        return new TrustMonthDto(
            row.Month!,
            group.ForecastCount,
            group.AuthorCount,
            group.Hidden,
            group.LowData,
            group.WithinRangeShare,
            group.MedianActualToP50);
    }
}
