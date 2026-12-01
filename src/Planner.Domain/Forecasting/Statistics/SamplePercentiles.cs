namespace Planner.Domain.Forecasting.Statistics;

/// <summary>The three numbers of a range, in whole minutes, with <c>P15 ≤ P50 ≤ P85</c> and each at least 1.</summary>
public sealed record PercentileRange(int P15Minutes, int P50Minutes, int P85Minutes);

/// <summary>
/// The one rule that turns a sample of times into P15 / P50 / P85 (docs/forecasting.md, step 5): the percentiles of the definition 7 of Hyndman
/// and Fan (<see cref="Percentile.Compute"/>), rounded half away from zero, at least 1 minute, and never decreasing. Used by the forecast of one
/// task and by the sum of a sprint plan, so that the two can never disagree about what a percentile is.
/// </summary>
public static class SamplePercentiles
{
    public const double LowQuantile = 0.15;
    public const double MiddleQuantile = 0.50;
    public const double HighQuantile = 0.85;

    /// <param name="sortedAscending">At least one value, in ascending order.</param>
    public static PercentileRange Of(IReadOnlyList<int> sortedAscending)
    {
        var p15 = Rounded(sortedAscending, LowQuantile);
        var p50 = Rounded(sortedAscending, MiddleQuantile);
        var p85 = Rounded(sortedAscending, HighQuantile);

        return new PercentileRange(Math.Min(p15, p50), p50, Math.Max(p85, p50));
    }

    private static int Rounded(IReadOnlyList<int> sortedAscending, double q)
        => Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(sortedAscending, q)));
}
