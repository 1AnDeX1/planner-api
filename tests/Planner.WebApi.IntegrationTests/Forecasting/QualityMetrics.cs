using Planner.Domain.Forecasting.Clustering;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>The metrics of the quality tests (docs/quality.md). Times are minutes; every formula is stated where it is defined.</summary>
internal static class QualityMetrics
{
    /// <summary>The range [P15, P85] is a central interval of nominal coverage 0.70, so <c>α = 1 − 0.70</c>.</summary>
    public const double Alpha = 0.30;

    /// <summary>With fewer tasks (or batches) than this a cell is not computed: it says <c>n</c> and "мало даних".</summary>
    public const int MinCell = 30;

    /// <summary>The pinball loss of the forecast <c>f</c> of the quantile <c>q</c>: <c>q·(y − f)</c> when <c>y ≥ f</c>, else <c>(1 − q)·(f − y)</c>.</summary>
    public static double Pinball(double q, double actual, double forecast)
        => actual >= forecast ? q * (actual - forecast) : (1 - q) * (forecast - actual);

    /// <summary>
    /// The interval score of Gneiting and Raftery for the central interval [l, u] of coverage <c>1 − α</c>:
    /// <c>(u − l) + (2/α)·(l − y)·[y &lt; l] + (2/α)·(y − u)·[y &gt; u]</c>. Smaller is better.
    /// </summary>
    public static double IntervalScore(double low, double high, double actual, double alpha = Alpha)
        => (high - low) + (2 / alpha * Math.Max(low - actual, 0)) + (2 / alpha * Math.Max(actual - high, 0));

    /// <summary><c>|ln max(f, 1) − ln y|</c>; its mean is the MALE.</summary>
    public static double LogError(double forecast, double actual) => Math.Abs(Math.Log(Math.Max(forecast, 1)) - Math.Log(actual));

    /// <summary><c>|f − y| / y</c>.</summary>
    public static double RelativeError(double forecast, double actual) => Math.Abs(forecast - actual) / actual;

    /// <summary>The quantile of ordered values by linear interpolation (definition 7 of Hyndman and Fan): <c>h = (n − 1)·q + 1</c>.</summary>
    public static double Quantile(IReadOnlyList<double> sortedAscending, double q)
    {
        var n = sortedAscending.Count;
        if (n == 0)
        {
            throw new ArgumentException("There must be at least one value.", nameof(sortedAscending));
        }

        var h = (n - 1) * q;
        var floor = (int)Math.Floor(h);
        return floor >= n - 1
            ? sortedAscending[n - 1]
            : sortedAscending[floor] + ((h - floor) * (sortedAscending[floor + 1] - sortedAscending[floor]));
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        return Quantile(sorted, 0.5);
    }
}

/// <summary>A statistic of <see cref="N"/> items with its bootstrap interval.</summary>
internal readonly record struct Estimate(int N, double Value, double Low, double High);

/// <summary>
/// The percentile bootstrap: <see cref="Replicates"/> samples of <c>n</c> items drawn from the <c>n</c> items with replacement, every item with
/// the same chance; the statistic of every sample; the interval is the 0.025 and 0.975 quantiles of those numbers. The items are taken as
/// independent. A paired difference is the statistic of a list of pairs, so the two sides are always resampled together.
/// The only source of randomness is <see cref="DeterministicRandom"/>, with a stream of its own for every label.
/// </summary>
internal static class Bootstrap
{
    public const int Replicates = 10_000;

    public const ulong Seed = 19;

    public const double Level = 0.95;

    public static Estimate Of<T>(IReadOnlyList<T> items, Func<IReadOnlyList<T>, double> statistic, string label, ulong seed = Seed, int replicates = Replicates)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(statistic);
        var n = items.Count;
        if (n == 0)
        {
            throw new ArgumentException("There must be at least one item.", nameof(items));
        }

        var random = new DeterministicRandom(DeterministicRandom.Derive(seed, label, 0));
        var sample = new T[n];
        var values = new double[replicates];
        for (var r = 0; r < replicates; r++)
        {
            for (var i = 0; i < n; i++)
            {
                sample[i] = items[random.NextInt(n)];
            }

            values[r] = statistic(sample);
        }

        Array.Sort(values);
        return new Estimate(
            n,
            statistic(items),
            QualityMetrics.Quantile(values, (1 - Level) / 2),
            QualityMetrics.Quantile(values, 1 - ((1 - Level) / 2)));
    }

    /// <summary>
    /// The percentile bootstrap that resamples whole <b>months</b> (a cluster bootstrap): the clusters are the calendar months the items belong
    /// to, <c>M</c> of them; every replicate draws <c>M</c> months with replacement, each with the same chance, takes <b>all</b> items of every
    /// drawn month (as many times as it was drawn) and computes the statistic over them, so the number of items differs between replicates.
    /// Items of one month stay together, which keeps what they share (the model of the month). With as few as 16 clusters the interval is
    /// only approximate. <see cref="Estimate.N"/> is the number of items, and the value is that of the items as they are.
    /// </summary>
    public static Estimate ByMonth<T>(
        IReadOnlyList<T> items,
        Func<T, DateTimeOffset> monthOf,
        Func<IReadOnlyList<T>, double> statistic,
        string label,
        ulong seed = Seed,
        int replicates = Replicates)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(monthOf);
        ArgumentNullException.ThrowIfNull(statistic);
        if (items.Count == 0)
        {
            throw new ArgumentException("There must be at least one item.", nameof(items));
        }

        // The months in the order of time, so that the numbers do not depend on the order of the items between months.
        var months = items.GroupBy(monthOf).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        var random = new DeterministicRandom(DeterministicRandom.Derive(seed, label, 0));
        var sample = new List<T>(items.Count * 2);
        var values = new double[replicates];
        for (var r = 0; r < replicates; r++)
        {
            sample.Clear();
            for (var i = 0; i < months.Length; i++)
            {
                sample.AddRange(months[random.NextInt(months.Length)]);
            }

            values[r] = statistic(sample);
        }

        Array.Sort(values);
        return new Estimate(
            items.Count,
            statistic(items),
            QualityMetrics.Quantile(values, (1 - Level) / 2),
            QualityMetrics.Quantile(values, 1 - ((1 - Level) / 2)));
    }

    /// <summary>The mean of a list of numbers (a share is the mean of zeros and ones), written as a loop: it runs for every replicate.</summary>
    public static double Mean(IReadOnlyList<double> values)
    {
        var sum = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            sum += values[i];
        }

        return sum / values.Count;
    }
}
