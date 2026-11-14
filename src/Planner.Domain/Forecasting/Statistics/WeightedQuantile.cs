namespace Planner.Domain.Forecasting.Statistics;

/// <summary>A value with a normalized weight; <see cref="Rank"/> orders equal values.</summary>
public readonly record struct WeightedValue(int Value, int Rank, double Weight);

/// <summary>
/// Weighted quantiles at the mid-cumulative positions: the sorted values get the positions <c>c_j = Σ_{l&lt;j} w_l + w_j/2</c>
/// and a quantile between two positions is interpolated linearly; outside the first and the last position it is the first or last value.
/// </summary>
public static class WeightedQuantile
{
    /// <summary>The quantile <paramref name="q"/> of the items (their weights add up to 1), as a real number.</summary>
    public static double Compute(IReadOnlyList<WeightedValue> items, double q)
        => Compute(items, [q])[0];

    /// <summary>The quantiles <paramref name="qs"/> of the items; the items need not be sorted.</summary>
    public static double[] Compute(IReadOnlyList<WeightedValue> items, ReadOnlySpan<double> qs)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            throw new ArgumentException("There must be at least one value.", nameof(items));
        }

        var sorted = items.OrderBy(item => item.Value).ThenBy(item => item.Rank).ToArray();

        var positions = new double[sorted.Length];
        var below = 0.0;
        for (var j = 0; j < sorted.Length; j++)
        {
            positions[j] = below + sorted[j].Weight / 2.0;
            below += sorted[j].Weight;
        }

        var result = new double[qs.Length];
        for (var i = 0; i < qs.Length; i++)
        {
            result[i] = At(sorted, positions, qs[i]);
        }

        return result;
    }

    /// <summary>Rounds half away from zero (for non-negative numbers: floor and the fractional part), unlike <see cref="Math.Round(double)"/>.</summary>
    public static int RoundHalfAwayFromZero(double value)
    {
        var floor = Math.Floor(value);
        return (int)(value - floor >= 0.5 ? floor + 1 : floor);
    }

    private static double At(WeightedValue[] sorted, double[] positions, double q)
    {
        if (q <= positions[0])
        {
            return sorted[0].Value;
        }

        var last = sorted.Length - 1;
        if (q >= positions[last])
        {
            return sorted[last].Value;
        }

        for (var j = 0; j < last; j++)
        {
            if (positions[j] <= q && q < positions[j + 1])
            {
                var t0 = sorted[j].Value;
                var t1 = sorted[j + 1].Value;
                return t0 + (q - positions[j]) / (positions[j + 1] - positions[j]) * (t1 - t0);
            }
        }

        return sorted[last].Value;
    }
}
