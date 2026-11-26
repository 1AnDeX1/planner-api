namespace Planner.Domain.Forecasting.Statistics;

/// <summary>Percentiles of an ordered sample by linear interpolation between the order statistics (the definition 7 of Hyndman and Fan).</summary>
public static class Percentile
{
    /// <summary>
    /// <c>h = (n − 1)·q + 1</c>, <c>P = y(⌊h⌋) + (h − ⌊h⌋)·(y(⌊h⌋+1) − y(⌊h⌋))</c> for <paramref name="sortedAscending"/> with <c>n ≥ 1</c> values.
    /// </summary>
    public static double Compute(IReadOnlyList<int> sortedAscending, double q)
    {
        ArgumentNullException.ThrowIfNull(sortedAscending);
        var n = sortedAscending.Count;
        if (n == 0)
        {
            throw new ArgumentException("There must be at least one value.", nameof(sortedAscending));
        }

        if (!(q >= 0.0 && q <= 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(q));
        }

        var h = ((n - 1) * q) + 1.0;
        var floor = (int)Math.Floor(h);
        if (floor >= n)
        {
            return sortedAscending[n - 1];
        }

        var low = sortedAscending[floor - 1];
        var high = sortedAscending[floor];
        return low + ((h - floor) * (high - low));
    }

    /// <summary>Rounds half away from zero (for non-negative numbers: floor and the fractional part), unlike <see cref="Math.Round(double)"/>.</summary>
    public static int RoundHalfAwayFromZero(double value)
    {
        var floor = Math.Floor(value);
        return (int)(value - floor >= 0.5 ? floor + 1 : floor);
    }
}
