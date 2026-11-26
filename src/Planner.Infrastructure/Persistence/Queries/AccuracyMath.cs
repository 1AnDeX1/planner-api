namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>The counts of a set of estimated issues: how many, how many people, the median of actual / estimate and how many are within the factor.</summary>
internal sealed record EstimateSummary(int IssueCount, int PersonCount, double? MedianRatio, int WithinCount, int OverrunCount);

/// <summary>The counts of a set of forecasts that have an actual time.</summary>
internal sealed record ForecastSummary(int ForecastCount, int AuthorCount, int WithinCount, double? MedianRatio);

/// <summary>
/// The arithmetic of the accuracy numbers, with the exact rules of the former SQL: the median is <c>percentile_cont(0.5)</c> (the
/// middle value, or the interpolation of the two middle ones; nulls are left out), "within the factor" is exact decimal arithmetic
/// (<c>actual × f ≥ estimate</c> and <c>actual ≤ estimate × f</c>, so a ratio of exactly 1.5 or 1/1.5 is inside), and the distinct counts
/// do not count nulls.
/// </summary>
internal static class AccuracyMath
{
    public static EstimateSummary Summarise(IReadOnlyCollection<EstimatedIssueRow> rows, decimal factor)
    {
        var ratios = rows
            .Where(row => row.EffortMinutes is not null)
            .Select(row => (double)row.EffortMinutes!.Value / row.EstimateMinutes)
            .ToList();

        return new EstimateSummary(
            rows.Count,
            rows.Where(row => row.PersonId is not null).Select(row => row.PersonId).Distinct().Count(),
            Median(ratios),
            rows.Count(row => WithinFactor(row.EffortMinutes, row.EstimateMinutes, factor)),
            rows.Count(row => row.EffortMinutes > row.EstimateMinutes));
    }

    public static ForecastSummary Summarise(IReadOnlyCollection<ResolvedForecastRow> rows)
    {
        var ratios = rows
            .Where(row => row is { ActualMinutes: not null, P50Minutes: not null and not 0 })
            .Select(row => (double)row.ActualMinutes!.Value / row.P50Minutes!.Value)
            .ToList();

        return new ForecastSummary(
            rows.Count,
            CountAuthors(rows),
            rows.Count(row => WithinRange(row.ActualMinutes, row.P15Minutes, row.P85Minutes)),
            Median(ratios));
    }

    public static int CountAuthors(IEnumerable<ResolvedForecastRow> rows)
        => rows.Where(row => row.CreatedByUserId is not null).Select(row => row.CreatedByUserId).Distinct().Count();

    /// <summary>The median of the values, or <c>null</c> when there are none.</summary>
    public static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        var position = (values.Count - 1) * 0.5;
        var low = (int)Math.Floor(position);
        var high = (int)Math.Ceiling(position);
        return low == high ? values[low] : values[low] + ((values[high] - values[low]) * (position - low));
    }

    private static bool WithinFactor(int? actual, int estimate, decimal factor)
        => actual is { } minutes && ((decimal)minutes * factor >= estimate) && (minutes <= (decimal)estimate * factor);

    private static bool WithinRange(int? actual, int? low, int? high)
        => actual is { } minutes && low is { } from && high is { } to && minutes >= from && minutes <= to;
}
