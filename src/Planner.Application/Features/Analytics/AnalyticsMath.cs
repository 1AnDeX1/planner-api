using System.Globalization;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Statistics;

namespace Planner.Application.Features.Analytics;

/// <summary>Whether an analytics page has numbers, and why not. An empty or a hidden page is an answer, never an error.</summary>
public enum AnalyticsStatus
{
    Ok,

    /// <summary>There is nothing to count yet.</summary>
    NoData,

    /// <summary>There is data, and showing it would tell about too few people.</summary>
    Hidden,

    /// <summary>Fewer samples than <see cref="AnalyticsRules.MinSamples"/>.</summary>
    InsufficientData,
}

/// <summary>Why a number is withheld.</summary>
public enum AnalyticsHiddenReason
{
    /// <summary>
    /// Too few different people stand behind the group, or showing it would let a group that is that small be worked out by subtraction.
    /// </summary>
    SmallGroup,
}

/// <summary>One bucket of the histogram of actual / P50: <c>From ≤ ratio &lt; To</c>; a null bound is open.</summary>
public sealed record CalibrationBucketDto(double? From, double? To, int Count);

/// <summary>The hits and the median of a set of forecasts that have an actual time.</summary>
internal sealed record ForecastNumbers(int Count, double? WithinRangeShare, double? MedianActualToP50);

/// <summary>The forecasts of the months that may be shown, and how many months were left out.</summary>
internal sealed record PublishedForecasts(IReadOnlyList<ResolvedForecast> Rows, int HiddenMonthCount);

/// <summary>One type of <see cref="AnalyticsMath.ByType"/>: its forecasts, and whether it must be withheld.</summary>
internal sealed record TypeForecasts(string Type, IReadOnlyList<ResolvedForecast> Rows, bool Hidden);

/// <summary>
/// The arithmetic of the analytics of plan 18: pure functions of rows the database returned. Medians and quartiles follow
/// <c>percentile_cont</c>, as everywhere in the analytics (docs/analytics.md).
/// </summary>
internal static class AnalyticsMath
{
    /// <summary>
    /// The edges of the histogram of actual / P50: <c>2^(k/2)</c> for <c>k = −4 … 4</c>, that is 1/4 to 4 in steps of a factor of √2,
    /// the same width on a logarithmic scale and symmetric around 1.
    /// </summary>
    public static IReadOnlyList<double> RatioEdges { get; } = [.. Enumerable.Range(-4, 9).Select(k => Math.Pow(2, k / 2.0))];

    public static int AuthorCount(IEnumerable<ResolvedForecast> rows)
        => rows.Where(row => row.AuthorId is not null).Select(row => row.AuthorId).Distinct().Count();

    /// <summary>
    /// The forecasts of the calendar months (UTC) that have at least <paramref name="minAuthors"/> different authors: exactly the months
    /// the trust page shows, so that no difference between the pages tells about a month it hides.
    /// </summary>
    public static PublishedForecasts ShownMonths(IReadOnlyList<ResolvedForecast> rows, int minAuthors)
    {
        var months = rows
            .GroupBy(row => row.CreatedAt.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture), StringComparer.Ordinal)
            .ToList();
        var shown = months.Where(month => AuthorCount(month) >= minAuthors).ToList();

        return new PublishedForecasts([.. shown.SelectMany(month => month)], months.Count - shown.Count);
    }

    public static ForecastNumbers Numbers(IReadOnlyList<ResolvedForecast> rows)
    {
        if (rows.Count == 0)
        {
            return new ForecastNumbers(0, null, null);
        }

        return new ForecastNumbers(
            rows.Count,
            (double)rows.Count(row => row.P15Minutes <= row.ActualMinutes && row.ActualMinutes <= row.P85Minutes) / rows.Count,
            Median(rows.Where(row => row.P50Minutes > 0).Select(row => (double)row.ActualMinutes / row.P50Minutes)));
    }

    /// <summary>Every bucket, the empty ones too.</summary>
    public static IReadOnlyList<CalibrationBucketDto> Histogram(IReadOnlyList<ResolvedForecast> rows)
    {
        var edges = RatioEdges;
        var counts = new int[edges.Count + 1];
        foreach (var row in rows.Where(row => row.P50Minutes > 0))
        {
            var ratio = (double)row.ActualMinutes / row.P50Minutes;
            counts[edges.Count(edge => ratio >= edge)]++;
        }

        return [.. counts.Select((count, index) => new CalibrationBucketDto(
            index == 0 ? null : edges[index - 1],
            index == edges.Count ? null : edges[index],
            count))];
    }

    /// <summary>
    /// The forecasts by type. A type with fewer than <paramref name="minAuthors"/> authors is hidden. Because the page of the calibration
    /// gives the numbers of all the rows, what is left after the shown types must itself have enough authors (or be nothing): while it
    /// does not, the smallest shown type is hidden too. Forecasts without a type belong to what is left and are never listed.
    /// The shown types come first, the biggest first; then the hidden ones by name.
    /// </summary>
    public static IReadOnlyList<TypeForecasts> ByType(IReadOnlyList<ResolvedForecast> rows, int minAuthors)
    {
        var untyped = rows.Where(row => string.IsNullOrEmpty(row.IssueType)).ToList();
        var types = rows
            .Where(row => !string.IsNullOrEmpty(row.IssueType))
            .GroupBy(row => row.IssueType!, StringComparer.Ordinal)
            .Select(group => new TypeForecasts(group.Key, [.. group], AuthorCount(group) < minAuthors))
            .ToList();

        while (true)
        {
            var left = untyped.Concat(types.Where(type => type.Hidden).SelectMany(type => type.Rows)).ToList();
            var next = types
                .Where(type => !type.Hidden)
                .OrderBy(type => type.Rows.Count)
                .ThenBy(type => type.Type, StringComparer.Ordinal)
                .FirstOrDefault();
            if (left.Count == 0 || AuthorCount(left) >= minAuthors || next is null)
            {
                break;
            }

            types[types.IndexOf(next)] = next with { Hidden = true };
        }

        return
        [
            .. types.Where(type => !type.Hidden).OrderByDescending(type => type.Rows.Count).ThenBy(type => type.Type, StringComparer.Ordinal),
            .. types.Where(type => type.Hidden).OrderBy(type => type.Type, StringComparer.Ordinal),
        ];
    }

    /// <summary>The median of the values, or null when there are none.</summary>
    public static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
        {
            return null;
        }

        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    /// <summary>The 25th, 50th and 75th percentiles in whole minutes (half away from zero) of at least one time.</summary>
    public static (int Lower, int Median, int Upper) Quartiles(IEnumerable<int> minutes)
    {
        var sorted = minutes.Order().ToArray();
        return (Quartile(0.25), Quartile(0.5), Quartile(0.75));

        int Quartile(double q) => Percentile.RoundHalfAwayFromZero(Percentile.Compute(sorted, q));
    }

    /// <summary>|predicted − actual| / actual, for an actual time above zero.</summary>
    public static double RelativeError(int predictedMinutes, int actualMinutes)
        => Math.Abs((double)predictedMinutes - actualMinutes) / actualMinutes;

    /// <summary>The reasons of a refusal, in the order of the checks of the engine.</summary>
    public static IReadOnlyList<AbstainReason> RefusalReasons { get; } = Enum.GetValues<AbstainReason>();
}
