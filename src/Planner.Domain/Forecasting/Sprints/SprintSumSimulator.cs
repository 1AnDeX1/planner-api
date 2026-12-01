using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Statistics;

namespace Planner.Domain.Forecasting.Sprints;

/// <summary>One task of the sum: the forecast it comes from and the sample its range was made of, in ascending order.</summary>
public sealed record SumItem(Guid ForecastId, IReadOnlyList<int> SortedSample);

/// <param name="Items">In the order of priority: the prefixes are taken in this order. Each forecast once.</param>
/// <param name="Seed">The base seed of the plan; with the forecast and its sample it makes the stream of one task.</param>
public sealed record SumRequest(
    IReadOnlyList<SumItem> Items,
    int CapacityMinutes,
    double Confidence,
    int Iterations,
    long Seed);

/// <summary>The chance that the first <paramref name="Count"/> tasks (the last of them being <paramref name="ForecastId"/>) fit into the capacity.</summary>
public sealed record PrefixFit(Guid ForecastId, int Count, double FitProbability);

/// <summary>What one task is on its own, computed from its sample, and its share of the variance of the sum.</summary>
public sealed record SumItemSummary(Guid ForecastId, PercentileRange Range, double MeanMinutes, double VarianceShare, int SampleSize);

/// <summary>A point of the empirical distribution function of the sum: the share of outcomes that take at most <paramref name="Minutes"/>.</summary>
public sealed record DistributionPoint(int Minutes, double Probability);

/// <param name="RecommendedCount">The longest prefix whose chance of fitting is at least the confidence asked for; 0 when not even the first task is.</param>
public sealed record SumResult(
    PercentileRange Total,
    double MeanMinutes,
    double FitProbability,
    int RecommendedCount,
    IReadOnlyList<PrefixFit> Prefixes,
    IReadOnlyList<SumItemSummary> Items,
    IReadOnlyList<DistributionPoint> Distribution);

/// <summary>
/// The sum of several forecasts by Monte-Carlo bootstrap (docs/forecasting.md, "Sum of several forecasts", ADR 0018): in every iteration one value
/// is drawn, each with the same chance, from the sample of every task, and the values are added. The tasks are taken as <b>independent</b>.
/// The percentiles of tasks must never be added: the percentile of a sum is not the sum of percentiles.
/// <para>
/// A pure and deterministic function. The stream of a task depends on the seed, <b>its forecast</b>, its sample and the number of iterations only:
/// adding, removing or moving other tasks and changing the capacity do not change its draws, and two forecasts with equal samples (two tasks of one
/// cluster) draw independently of each other.
/// </para>
/// <para>With one task nothing is simulated: every number comes straight from its sample, so the range is exactly that of the forecast.</para>
/// </summary>
public static class SprintSumSimulator
{
    /// <summary>The most points of the distribution function an answer carries.</summary>
    public const int MaxDistributionPoints = 100;

    public static SumResult Run(SumRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureValid(request);

        return request.Items.Count == 1 ? Single(request) : Simulate(request);
    }

    /// <summary>SHA-256 of the sample, lower-case hex: equal samples give equal text on every platform.</summary>
    public static string SampleHash(IReadOnlyList<int> sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var text = string.Join(',', sample.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The generator of one task.</summary>
    public static DeterministicRandom StreamOf(long seed, Guid forecastId, IReadOnlyList<int> sample, int iterations)
        => new(DeterministicRandom.Derive(
            unchecked((ulong)seed),
            string.Create(CultureInfo.InvariantCulture, $"{forecastId:N}:{SampleHash(sample)}"),
            iterations));

    private static SumResult Single(SumRequest request)
    {
        var item = request.Items[0];
        var sample = item.SortedSample;
        var fit = Share(sample, request.CapacityMinutes);
        var range = SamplePercentiles.Of(sample);
        var mean = Mean(sample);

        return new SumResult(
            range,
            mean,
            fit,
            fit >= request.Confidence ? 1 : 0,
            [new PrefixFit(item.ForecastId, 1, fit)],
            [new SumItemSummary(item.ForecastId, range, mean, Variance(sample) > 0 ? 1 : 0, sample.Count)],
            Distribution(sample));
    }

    private static SumResult Simulate(SumRequest request)
    {
        var iterations = request.Iterations;
        var sums = new int[iterations];
        var prefixes = new List<PrefixFit>(request.Items.Count);
        var recommended = 0;

        for (var position = 0; position < request.Items.Count; position++)
        {
            var item = request.Items[position];
            var sample = item.SortedSample;
            var random = StreamOf(request.Seed, item.ForecastId, sample, iterations);
            var fitting = 0;

            // The running sums are the prefix of this length in every iteration, so one pass gives the whole curve.
            for (var i = 0; i < iterations; i++)
            {
                sums[i] = checked(sums[i] + sample[random.NextInt(sample.Count)]);
                if (sums[i] <= request.CapacityMinutes)
                {
                    fitting++;
                }
            }

            var fit = (double)fitting / iterations;
            prefixes.Add(new PrefixFit(item.ForecastId, position + 1, fit));

            // The curve never rises (every task takes time), so the last prefix that passes is the longest one.
            if (fit >= request.Confidence)
            {
                recommended = position + 1;
            }
        }

        Array.Sort(sums);

        var variances = request.Items.Select(item => Variance(item.SortedSample)).ToArray();
        var totalVariance = variances.Sum();
        var items = request.Items
            .Select((item, index) => new SumItemSummary(
                item.ForecastId,
                SamplePercentiles.Of(item.SortedSample),
                Mean(item.SortedSample),
                totalVariance > 0 ? variances[index] / totalVariance : 0,
                item.SortedSample.Count))
            .ToList();

        return new SumResult(
            SamplePercentiles.Of(sums),
            Mean(sums),
            prefixes[^1].FitProbability,
            recommended,
            prefixes,
            items,
            Distribution(sums));
    }

    /// <summary>Up to <see cref="MaxDistributionPoints"/> points, evenly spaced between the smallest and the largest value (every whole minute when there are fewer).</summary>
    private static List<DistributionPoint> Distribution(IReadOnlyList<int> sorted)
    {
        var min = sorted[0];
        var max = sorted[^1];
        var count = (int)Math.Min((long)max - min + 1, MaxDistributionPoints);
        var points = new List<DistributionPoint>(count);

        for (var i = 0; i < count; i++)
        {
            var minutes = count == 1 ? max : (int)(min + ((long)i * (max - min) / (count - 1)));
            points.Add(new DistributionPoint(minutes, Share(sorted, minutes)));
        }

        return points;
    }

    /// <summary>The share of the ordered values that are at most <paramref name="limit"/>.</summary>
    private static double Share(IReadOnlyList<int> sorted, int limit)
    {
        var low = 0;
        var high = sorted.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (sorted[middle] <= limit)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return (double)low / sorted.Count;
    }

    private static double Mean(IReadOnlyList<int> values)
    {
        var sum = 0L;
        for (var i = 0; i < values.Count; i++)
        {
            sum += values[i];
        }

        return (double)sum / values.Count;
    }

    /// <summary>The variance of one draw from the sample (divided by n: the sample is the whole distribution that is drawn from).</summary>
    private static double Variance(IReadOnlyList<int> sample)
    {
        var mean = Mean(sample);
        var squares = 0.0;
        for (var i = 0; i < sample.Count; i++)
        {
            var difference = sample[i] - mean;
            squares += difference * difference;
        }

        return squares / sample.Count;
    }

    private static void EnsureValid(SumRequest request)
    {
        if (request.Items is null || request.Items.Count == 0)
        {
            throw new ArgumentException("There must be at least one task.", nameof(request));
        }

        if (request.Iterations <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The number of iterations must be positive.");
        }

        var seen = new HashSet<Guid>();
        foreach (var item in request.Items)
        {
            if (!seen.Add(item.ForecastId))
            {
                throw new ArgumentException("A forecast takes part once.", nameof(request));
            }

            var sample = item.SortedSample;
            if (sample is null || sample.Count == 0)
            {
                throw new ArgumentException("A task needs a sample.", nameof(request));
            }

            for (var i = 0; i < sample.Count; i++)
            {
                if (sample[i] <= 0 || (i > 0 && sample[i] < sample[i - 1]))
                {
                    throw new ArgumentException("A sample holds positive times in ascending order.", nameof(request));
                }
            }
        }
    }
}
