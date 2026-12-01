using System.Text.Json;
using Planner.Domain.Forecasting.Sprints;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting.Sprints;

/// <summary>Plan 16: the sum of several forecasts (docs/forecasting.md, "Sum of several forecasts", ADR 0018).</summary>
[Trait("Plan", "16")]
[Trait("UC", "UC-11")]
public class SprintSumSimulatorTests
{
    private static readonly Guid A = new("0192a3f6-0000-7000-8000-00000000000a");
    private static readonly Guid B = new("0192a3f6-0000-7000-8000-00000000000b");
    private static readonly Guid C = new("0192a3f6-0000-7000-8000-00000000000c");
    private static readonly Guid D = new("0192a3f6-0000-7000-8000-00000000000d");

    private static SumItem Item(Guid id, params int[] sample) => new(id, sample);

    private static SumResult Run(int capacity, params SumItem[] items) => Run(capacity, 0.85, 10_000, items);

    private static SumResult Run(int capacity, double confidence, int iterations, params SumItem[] items)
        => SprintSumSimulator.Run(new SumRequest(items, capacity, confidence, iterations, 42));

    private static string Text<T>(T value) => JsonSerializer.Serialize(value);

    // ---- one task -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(new[] { 5 })]
    [InlineData(new[] { 60, 540 })]
    [InlineData(new[] { 10, 20, 30, 40, 50, 60, 70 })]
    [InlineData(new[] { 7, 7, 8, 9, 100, 101, 102, 103, 104, 2000 })]
    public void OneTask_HasExactlyTheRangeOfItsSample_AndEverythingElseFromItToo(int[] sample)
    {
        const int capacity = 60;

        var result = Run(capacity, Item(A, sample));

        result.Total.ShouldBe(SamplePercentiles.Of(sample));
        result.MeanMinutes.ShouldBe(sample.Average(), 1e-9);
        var fit = (double)sample.Count(minutes => minutes <= capacity) / sample.Length;
        result.FitProbability.ShouldBe(fit);
        result.Prefixes.ShouldBe([new PrefixFit(A, 1, fit)]);
        result.RecommendedCount.ShouldBe(fit >= 0.85 ? 1 : 0);
        result.Items.Single().Range.ShouldBe(result.Total);
        result.Items.Single().VarianceShare.ShouldBe(sample.Distinct().Count() > 1 ? 1 : 0);
        result.Distribution[^1].ShouldBe(new DistributionPoint(sample[^1], 1));
    }

    [Fact]
    public void OneTask_DoesNotDependOnTheNumberOfIterationsOrTheSeed()
    {
        SumItem[] items = [Item(A, 10, 25, 90)];

        var few = SprintSumSimulator.Run(new SumRequest(items, 30, 0.5, 2_000, 1));
        var many = SprintSumSimulator.Run(new SumRequest(items, 30, 0.5, 50_000, 987));

        Text(few).ShouldBe(Text(many));
    }

    /// <summary>The invariant of the plan against the real engine: a plan of one task has exactly the numbers of its forecast.</summary>
    [Theory]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(30)]
    public void OneTask_GivesExactlyTheRangeOfTheEngine(int issues)
    {
        var history = Enumerable.Range(0, issues)
            .Select(i => Issue($"P-{i:000}", tokens: ["export", "report", $"w{i}"], daysBeforeAsOf: 2 + i, minutes: 61 + (i * i * 7)))
            .ToList();
        var forecast = ForecastBuilders.Run(
            Request(tokens: ["export", "report"]),
            history,
            ForecastParameters.Default with { NCl = 1000, WMax = 1000 });
        forecast.SampleMinutes.ShouldNotBeNull();
        forecast.SampleMinutes.Count.ShouldBe(forecast.AnalogCount);

        var sum = Run(100, Item(A, [.. forecast.SampleMinutes]));

        sum.Total.ShouldBe(new PercentileRange(forecast.P15Minutes!.Value, forecast.P50Minutes!.Value, forecast.P85Minutes!.Value));
    }

    // ---- small examples with a known answer -----------------------------------------------------------------------------

    /// <summary>
    /// Two forecasts with the <b>same</b> sample (two tasks of one cluster) are summed as independent ones: {1 h, 9 h} twice gives 2 h, 10 h and
    /// 18 h in about 25 %, 50 % and 25 % of the outcomes — not 2 h or 18 h only, which is what one stream for both would give.
    /// </summary>
    [Theory]
    [InlineData(2_000, 0.035)]
    [InlineData(10_000, 0.015)]
    [InlineData(50_000, 0.007)]
    public void TwoForecastsWithEqualSamples_AreSummedAsIndependent(int iterations, double tolerance)
    {
        SumItem[] items = [Item(A, 60, 540), Item(B, 60, 540)];

        double AtMost(int capacity) => Run(capacity, 0.85, iterations, items).FitProbability;

        AtMost(119).ShouldBe(0);
        AtMost(120).ShouldBe(0.25, tolerance);
        (AtMost(600) - AtMost(599)).ShouldBe(0.50, tolerance);
        AtMost(599).ShouldBe(AtMost(120));
        (1 - AtMost(1079)).ShouldBe(0.25, tolerance);
        AtMost(1080).ShouldBe(1);

        var result = Run(600, 0.85, iterations, items);
        result.Total.ShouldBe(new PercentileRange(120, 600, 1080));
        result.MeanMinutes.ShouldBe(600, 600 * tolerance * 2);
    }

    [Fact]
    public void ManyPairsOfEqualSamples_NeverDrawTogether()
    {
        // Whatever the two forecasts are, the middle outcome (one of each) is there about half of the time.
        for (var pair = 0; pair < 50; pair++)
        {
            SumItem[] items =
            [
                Item(new Guid(pair + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]), 60, 540),
                Item(new Guid(pair + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 2]), 60, 540),
            ];

            var middle = Run(600, items).FitProbability - Run(599, items).FitProbability;

            middle.ShouldBe(0.5, 0.03, $"pair {pair}");
        }
    }

    [Fact]
    public void TheMedianOfASum_IsNotTheSumOfTheMedians()
    {
        // Each task takes an hour two times out of three and ten hours otherwise: both are short only 4 times out of 9.
        var result = Run(120, Item(A, 60, 60, 600), Item(B, 60, 60, 600));

        result.Items.Select(item => item.Range.P50Minutes).ShouldBe([60, 60]);
        result.Total.P50Minutes.ShouldBe(660);
        result.Total.P50Minutes.ShouldNotBe(result.Items.Sum(item => item.Range.P50Minutes));
        result.FitProbability.ShouldBe(4.0 / 9, 0.015);
    }

    [Fact]
    public void ConstantSamples_GiveTheirSumAndNoVariance()
    {
        var result = Run(300, Item(A, 100, 100), Item(B, 200));

        result.Total.ShouldBe(new PercentileRange(300, 300, 300));
        result.MeanMinutes.ShouldBe(300);
        result.FitProbability.ShouldBe(1);
        result.RecommendedCount.ShouldBe(2);
        result.Items.ShouldAllBe(item => item.VarianceShare == 0);
        result.Distribution.ShouldBe([new DistributionPoint(300, 1)]);
    }

    [Fact]
    public void TheShareOfTheVariance_IsTheVarianceOfTheSampleOverTheSum()
    {
        // The variances of one draw are 100 and 400.
        var result = Run(100, Item(A, 10, 30), Item(B, 10, 50), Item(C, 20));

        result.Items.Select(item => item.VarianceShare).ShouldBe([0.2, 0.8, 0], 1e-12);
        result.Items.Sum(item => item.VarianceShare).ShouldBe(1, 1e-12);
        result.Items.Select(item => item.MeanMinutes).ShouldBe([20, 30, 20]);
        result.Items.Select(item => item.SampleSize).ShouldBe([2, 2, 1]);
        result.Items.Select(item => item.Range).ShouldBe([SamplePercentiles.Of([10, 30]), SamplePercentiles.Of([10, 50]), SamplePercentiles.Of([20])]);
    }

    // ---- determinism and independence of the neighbours -------------------------------------------------------------------

    private static SumItem[] Three() => [Item(A, 30, 60, 90, 400), Item(B, 15, 45, 200), Item(C, 100, 110, 130, 150, 700)];

    [Fact]
    public void TheSameRequest_GivesTheSameAnswer()
        => Text(Run(300, Three())).ShouldBe(Text(Run(300, Three())));

    [Theory]
    [InlineData(150)]
    [InlineData(300)]
    [InlineData(600)]
    public void AddingATask_DoesNotChangeTheDrawsOfTheOthers(int capacity)
    {
        var two = Run(capacity, Three()[..2]);
        var three = Run(capacity, Three());
        var four = Run(capacity, [.. Three(), Item(D, 1, 1000)]);

        // A prefix of the longer plan is the shorter plan, outcome by outcome.
        three.Prefixes[1].FitProbability.ShouldBe(two.FitProbability);
        four.Prefixes[2].FitProbability.ShouldBe(three.FitProbability);
        four.Prefixes.Take(3).ShouldBe(three.Prefixes);
    }

    [Fact]
    public void TheOrder_ChangesTheCurveOfPrefixes_AndNothingAboutTheSum()
    {
        var items = Three();

        var forward = Run(300, items);
        var backward = Run(300, [items[2], items[1], items[0]]);

        backward.Total.ShouldBe(forward.Total);
        backward.MeanMinutes.ShouldBe(forward.MeanMinutes);
        backward.FitProbability.ShouldBe(forward.FitProbability);
        backward.Distribution.ShouldBe(forward.Distribution);
        backward.Items.OrderBy(item => item.ForecastId).Select(item => item.VarianceShare)
            .ShouldBe(forward.Items.OrderBy(item => item.ForecastId).Select(item => item.VarianceShare), 1e-12);
        backward.Prefixes.Select(prefix => prefix.ForecastId).ShouldBe([C, B, A]);
    }

    [Fact]
    public void TheCapacity_ChangesTheChanceOnly_NotTheDraws()
    {
        var small = Run(1, Three());
        var large = Run(1_000_000, Three());

        large.Total.ShouldBe(small.Total);
        large.MeanMinutes.ShouldBe(small.MeanMinutes);
        large.Distribution.ShouldBe(small.Distribution);
    }

    [Fact]
    public void TheStreamOfATask_DependsOnTheSeedTheForecastTheSampleAndTheIterations_AndOnNothingElse()
    {
        static ulong[] First(long seed, Guid id, int[] sample, int iterations)
        {
            var random = SprintSumSimulator.StreamOf(seed, id, sample, iterations);
            return [random.NextUInt64(), random.NextUInt64(), random.NextUInt64()];
        }

        var reference = First(42, A, [1, 2, 3], 10_000);

        First(42, A, [1, 2, 3], 10_000).ShouldBe(reference);
        First(43, A, [1, 2, 3], 10_000).ShouldNotBe(reference);
        First(42, B, [1, 2, 3], 10_000).ShouldNotBe(reference);
        First(42, A, [1, 2, 4], 10_000).ShouldNotBe(reference);
        First(42, A, [1, 2, 3], 10_001).ShouldNotBe(reference);
    }

    [Fact]
    public void TheHashOfASample_TellsSamplesApart()
    {
        SprintSumSimulator.SampleHash([1, 23]).ShouldBe(SprintSumSimulator.SampleHash([1, 23]));
        SprintSumSimulator.SampleHash([1, 23]).ShouldNotBe(SprintSumSimulator.SampleHash([12, 3]));
        SprintSumSimulator.SampleHash([1, 23]).Length.ShouldBe(64);
    }

    // ---- prefixes and extreme capacities ------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.7)]
    [InlineData(0.85)]
    [InlineData(0.95)]
    public void TheCurveOfPrefixesNeverRises_AndTheRecommendationIsTheLongestPrefixThatReachesTheConfidence(double confidence)
    {
        SumItem[] items = [.. Three(), Item(D, 5, 500)];
        foreach (var capacity in new[] { 1, 100, 200, 300, 500, 800, 1200, 100_000 })
        {
            var result = Run(capacity, confidence, 10_000, items);

            result.Prefixes.Select(prefix => prefix.Count).ShouldBe([1, 2, 3, 4]);
            result.Prefixes.Zip(result.Prefixes.Skip(1)).ShouldAllBe(pair => pair.Second.FitProbability <= pair.First.FitProbability);
            result.Prefixes[^1].FitProbability.ShouldBe(result.FitProbability);
            result.RecommendedCount.ShouldBe(result.Prefixes.Count(prefix => prefix.FitProbability >= confidence), $"capacity {capacity}");
        }
    }

    [Fact]
    public void ATinyCapacity_FitsNothing_AndAHugeOneEverything()
    {
        var nothing = Run(1, Three());
        nothing.FitProbability.ShouldBe(0);
        nothing.RecommendedCount.ShouldBe(0);

        var everything = Run(int.MaxValue, Three());
        everything.FitProbability.ShouldBe(1);
        everything.RecommendedCount.ShouldBe(3);
    }

    [Fact]
    public void TheSum_StaysBetweenTheSumsOfTheSmallestAndTheLargestValues()
    {
        var result = Run(300, Three());

        result.Distribution[0].Minutes.ShouldBeGreaterThanOrEqualTo(30 + 15 + 100);
        result.Distribution[^1].Minutes.ShouldBeLessThanOrEqualTo(400 + 200 + 700);
        Run(400 + 200 + 700, Three()).FitProbability.ShouldBe(1);
        Run(30 + 15 + 100 - 1, Three()).FitProbability.ShouldBe(0);
    }

    [Fact]
    public void TheDistribution_HasUpTo100Points_RisingToOne()
    {
        var result = Run(300, Three());

        result.Distribution.Count.ShouldBe(SprintSumSimulator.MaxDistributionPoints);
        result.Distribution.Zip(result.Distribution.Skip(1))
            .ShouldAllBe(pair => pair.Second.Minutes > pair.First.Minutes && pair.Second.Probability >= pair.First.Probability);
        result.Distribution[0].Probability.ShouldBeGreaterThan(0);
        result.Distribution[^1].Probability.ShouldBe(1);

        // A narrow sum has a point for every minute.
        var narrow = Run(10, Item(A, 1, 2), Item(B, 1, 3));
        narrow.Distribution.Select(point => point.Minutes).ShouldBe([2, 3, 4, 5]);
    }

    [Fact]
    public void FiftyTasksWithTheLargestNumberOfIterations_AreSummed()
    {
        var items = Enumerable.Range(0, 50)
            .Select(i => Item(new Guid(i + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]), 600_000))
            .ToArray();

        var result = Run(int.MaxValue, 0.85, 50_000, items);

        result.Total.P85Minutes.ShouldBe(30_000_000);
    }

    // ---- what is refused ----------------------------------------------------------------------------------------------

    public static TheoryData<string, SumRequest> Invalid() => new()
    {
        { "no task", new SumRequest([], 1, 0.5, 100, 1) },
        { "no iterations", new SumRequest([Item(A, 1)], 1, 0.5, 0, 1) },
        { "a task twice", new SumRequest([Item(A, 1), Item(A, 2)], 1, 0.5, 100, 1) },
        { "an empty sample", new SumRequest([Item(A)], 1, 0.5, 100, 1) },
        { "a sample out of order", new SumRequest([Item(A, 2, 1)], 1, 0.5, 100, 1) },
        { "a time of zero", new SumRequest([Item(A, 0, 1)], 1, 0.5, 100, 1) },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void AnInvalidRequest_IsRefused(string what, SumRequest request)
        => Should.Throw<ArgumentException>(() => SprintSumSimulator.Run(request), what);
}
