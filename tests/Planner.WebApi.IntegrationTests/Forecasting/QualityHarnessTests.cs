using System.Globalization;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>The metrics of the quality tests on small examples with a known answer (plan 19). No database.</summary>
[Trait("Category", "Quality")]
[Trait("Plan", "19")]
public class QualityMetricsTests
{
    private const double Tolerance = 1e-9;

    [Theory]
    [InlineData(0.85, 10, 4, 5.1)] // the actual is above the forecast: q (y − f)
    [InlineData(0.85, 4, 10, 0.9)] // below it: (1 − q) (f − y)
    [InlineData(0.15, 10, 4, 0.9)]
    [InlineData(0.50, 4, 10, 3.0)]
    [InlineData(0.50, 7, 7, 0.0)]
    public void Pinball_OfAKnownExample(double q, double actual, double forecast, double expected)
        => QualityMetrics.Pinball(q, actual, forecast).ShouldBe(expected, Tolerance);

    [Theory]
    [InlineData(5, 6.0)] // inside: the width
    [InlineData(2, 6.0)] // on an end: still inside
    [InlineData(8, 6.0)]
    [InlineData(1, 6.0 + (2 / 0.3))] // below: width + (2/α)·1
    [InlineData(11, 6.0 + 20.0)] // above: width + (2/α)·3
    public void IntervalScore_OfAKnownExample(double actual, double expected)
        => QualityMetrics.IntervalScore(2, 8, actual).ShouldBe(expected, Tolerance);

    [Fact]
    public void IntervalScore_IsTheTwoPinballLossesTimesTwoOverAlpha()
    {
        foreach (var actual in new double[] { 1, 2, 5, 8, 30 })
        {
            var pinball = QualityMetrics.Pinball(0.15, actual, 2) + QualityMetrics.Pinball(0.85, actual, 8);

            QualityMetrics.IntervalScore(2, 8, actual).ShouldBe(2 / QualityMetrics.Alpha * pinball, Tolerance);
        }
    }

    [Fact]
    public void Errors_AndCoverage_OfKnownExamples()
    {
        QualityMetrics.LogError(200, 100).ShouldBe(Math.Log(2), Tolerance);
        QualityMetrics.LogError(0, 100).ShouldBe(Math.Log(100), Tolerance, "a forecast below one minute counts as one");
        QualityMetrics.RelativeError(150, 100).ShouldBe(0.5, Tolerance);
        QualityMetrics.RelativeError(50, 100).ShouldBe(0.5, Tolerance);

        var row = new QualityRow("A-1", DateTimeOffset.UnixEpoch, 10, TargetSource.Worklog, 12, 5, false, 10, 15, 20);
        row.Covered.ShouldBeTrue("an actual on an end of the range is inside it");
        (row with { Actual = 21 }).Covered.ShouldBeFalse();
        row.HasFactAndEstimate.ShouldBeTrue();
        (row with { Source = TargetSource.Estimate }).HasFactAndEstimate.ShouldBeFalse();
        (row with { HumanEstimate = 0 }).HasFactAndEstimate.ShouldBeFalse();
        (row with { HumanEstimate = null }).HasFactAndEstimate.ShouldBeFalse();
    }

    [Fact]
    public void Quantile_IsTheDefinition7_OfTheEngine()
    {
        QualityMetrics.Quantile([1, 2, 3, 4], 0.5).ShouldBe(2.5, Tolerance);
        QualityMetrics.Quantile([1, 2, 3, 4], 0).ShouldBe(1);
        QualityMetrics.Quantile([1, 2, 3, 4], 1).ShouldBe(4);
        QualityMetrics.Median([9, 1, 5]).ShouldBe(5);

        int[] values = [3, 5, 8, 13, 21, 34, 55];
        foreach (var q in new[] { 0.025, 0.15, 0.5, 0.85, 0.975 })
        {
            QualityMetrics.Quantile([.. values.Select(v => (double)v)], q).ShouldBe(Percentile.Compute(values, q), Tolerance);
        }
    }

    [Fact]
    public void Bootstrap_IsReproducedByItsSeedAndLabel()
    {
        double[] items = [.. Enumerable.Range(0, 80).Select(i => (double)((i * 37) % 23))];

        var first = Bootstrap.Of<double>(items, Bootstrap.Mean, "label", seed: 7, replicates: 2000);
        var again = Bootstrap.Of<double>(items, Bootstrap.Mean, "label", seed: 7, replicates: 2000);
        var otherSeed = Bootstrap.Of<double>(items, Bootstrap.Mean, "label", seed: 8, replicates: 2000);
        var otherLabel = Bootstrap.Of<double>(items, Bootstrap.Mean, "another", seed: 7, replicates: 2000);

        again.ShouldBe(first);
        otherSeed.ShouldNotBe(first);
        otherLabel.ShouldNotBe(first);
        first.Value.ShouldBe(items.Average(), Tolerance);
        first.Low.ShouldBeLessThan(first.Value);
        first.High.ShouldBeGreaterThan(first.Value);
    }

    [Fact]
    public void Bootstrap_OfEqualItems_IsAPoint_AndOfAHalfAndHalfSample_IsTheKnownInterval()
    {
        var equal = Bootstrap.Of<double>([.. Enumerable.Repeat(4.0, 50)], Bootstrap.Mean, "equal");

        (equal.Value, equal.Low, equal.High).ShouldBe((4.0, 4.0, 4.0));

        // 200 zeros and ones, half each: the mean of a resample is Binomial(200, 0.5)/200, whose 95 % interval is about 0.5 ± 0.069.
        var half = Bootstrap.Of<double>([.. Enumerable.Range(0, 200).Select(i => (double)(i % 2))], Bootstrap.Mean, "half");

        half.N.ShouldBe(200);
        half.Value.ShouldBe(0.5, Tolerance);
        half.Low.ShouldBeInRange(0.42, 0.44);
        half.High.ShouldBeInRange(0.56, 0.58);
    }
}

/// <summary>The bootstrap that resamples whole months (plan 19) on examples with a known answer. No database.</summary>
[Trait("Category", "Quality")]
[Trait("Plan", "19")]
public class MonthBootstrapTests
{
    private static DateTimeOffset Month(int number) => new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(number);

    private static double Mean(IReadOnlyList<(int Month, double Value)> items) => items.Average(i => i.Value);

    private static Estimate ByMonth(IReadOnlyList<(int Month, double Value)> items, string label = "label", ulong seed = Bootstrap.Seed, int replicates = Bootstrap.Replicates)
        => Bootstrap.ByMonth(items, i => Month(i.Month), Mean, label, seed, replicates);

    [Fact]
    public void ByMonth_OfTwoMonths_HasTheKnownOutcomes()
    {
        // Ten zeros in one month, thirty ones in the other. Two months are drawn: both the first (mean 0, chance 1/4), both the second
        // (mean 1, chance 1/4), or one of each (30/40). So the 95 % interval is [0, 1] around 0.75.
        (int, double)[] items = [.. Enumerable.Repeat((0, 0.0), 10), .. Enumerable.Repeat((1, 1.0), 30)];
        var seen = new List<double>();

        var estimate = Bootstrap.ByMonth<(int Month, double Value)>(items, i => Month(i.Month), sample =>
        {
            var mean = Mean(sample);
            seen.Add(mean);
            return mean;
        }, "known", replicates: 4000);

        (estimate.N, estimate.Value, estimate.Low, estimate.High).ShouldBe((40, 0.75, 0.0, 1.0));
        seen.Distinct().Order().ShouldBe([0.0, 0.75, 1.0]);
        (seen.Take(4000).Count(m => m == 0.75) / 4000.0).ShouldBeInRange(0.46, 0.54);
    }

    [Fact]
    public void ByMonth_TakesAMonthWholeAsOftenAsItIsDrawn()
    {
        (int Month, double Value)[] items = [.. Enumerable.Range(0, 5).SelectMany(m => Enumerable.Range(0, m + 3).Select(i => (m, (double)i)))];
        var sizes = items.GroupBy(i => i.Month).ToDictionary(g => g.Key, g => g.Count());
        var replicates = 0;

        Bootstrap.ByMonth(items, i => Month(i.Month), sample =>
        {
            var drawn = sample.GroupBy(i => i.Month).ToArray();
            drawn.ShouldAllBe(g => g.Count() % sizes[g.Key] == 0);
            drawn.Sum(g => g.Count() / sizes[g.Key]).ShouldBe(5, "as many months are drawn as there are");
            replicates++;
            return Mean(sample);
        }, "whole", replicates: 200);

        replicates.ShouldBe(201, "the replicates and the items as they are");
    }

    [Fact]
    public void ByMonth_IsReproducedBySeedAndLabel_AndDoesNotDependOnTheOrderOfTheMonths()
    {
        (int Month, double Value)[] items = [.. Enumerable.Range(0, 120).Select(i => (i / 10, (double)((i * 37) % 23)))];

        var first = ByMonth(items, replicates: 2000);

        ByMonth(items, replicates: 2000).ShouldBe(first);
        ByMonth([.. items.OrderByDescending(i => i.Month)], replicates: 2000).ShouldBe(first);
        ByMonth(items, label: "another", replicates: 2000).ShouldNotBe(first);
        ByMonth(items, seed: 20, replicates: 2000).ShouldNotBe(first);
    }

    [Fact]
    public void ByMonth_IsWiderThanTheBootstrapOfItems_WhenAMonthIsAlikeWithin_AndAPointForOneMonth()
    {
        // Sixteen months, thirty items each, every month all zeros or all ones.
        (int Month, double Value)[] items = [.. Enumerable.Range(0, 16).SelectMany(m => Enumerable.Repeat((m, (double)(m % 2)), 30))];

        var byItem = Bootstrap.Of<(int Month, double Value)>(items, Mean, "items", replicates: 2000);
        var byMonth = ByMonth(items, replicates: 2000);

        byMonth.Value.ShouldBe(byItem.Value);
        (byMonth.High - byMonth.Low).ShouldBeGreaterThan(3 * (byItem.High - byItem.Low));

        var one = ByMonth([.. items.Where(i => i.Month == 1)], replicates: 100);
        (one.Value, one.Low, one.High).ShouldBe((1.0, 1.0, 1.0));
    }
}

/// <summary>The protocol of the rolling origin and the batches of the sum on a small made-up history (plan 19): no leak, the same numbers again. No database.</summary>
[Trait("Category", "Quality")]
[Trait("Plan", "19")]
public class QualityProtocolTests
{
    private const int Months = 6;
    private const int PerMonth = 40;

    private static readonly string[] Types = ["bug", "story"];

    // Every month has a word of its own, so that a word of a later month in a vocabulary would show a leak.
    private static HistorySnapshot History(Func<int, int, int>? minutes = null)
    {
        var issues = new List<HistoricalIssue>();
        for (var month = 0; month < Months; month++)
        {
            for (var n = 0; n < PerMonth; n++)
            {
                var theme = n % 4;
                var number = (month * PerMonth) + n + 1;
                var time = minutes?.Invoke(month, n) ?? 30 + (theme * 60) + ((number * 17) % 50);
                issues.Add(new HistoricalIssue(
                    SprintSumEvaluation.ForecastIdOf($"T-{number}"),
                    string.Create(CultureInfo.InvariantCulture, $"T-{number:D4}"),
                    Types[n % 2],
                    new HashSet<string> { $"label{theme}" },
                    new HashSet<string> { $"area{theme}" },
                    [$"theme{theme}", $"word{theme}", $"extra{n % 7}", Marker(month)],
                    null,
                    new DateTimeOffset(2026, month + 1, 1 + (n % 27), 12, 0, 0, TimeSpan.Zero),
                    time,
                    time + 15));
            }
        }

        return new HistorySnapshot(Guid.Empty, 1, QualityProtocol.Typed(issues));
    }

    private static string Marker(int month) => $"month{month}";

    private static List<QualityRow> Run(HistorySnapshot history) => QualityProtocol.Engine(history, TextMode.Words, [("V3", ForecastParameters.Default)])["V3"];

    private static IEnumerable<string> Shown(IEnumerable<QualityRow> rows)
        => rows.Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Key} {r.Month:yyyy-MM} {r.Refused} {r.P15} {r.P50} {r.P85} {r.Merged} {string.Join(',', r.Sample ?? [])}"));

    [Fact]
    public void Months_SplitTheHistoryAtTheStartOfTheMonth()
    {
        var history = History();

        var months = QualityProtocol.Months(history.Issues);

        months.Select(m => m.Start.Month).ShouldBe([3, 4, 5, 6], "January and February give the 60 issues the first forecast month needs");
        foreach (var month in months)
        {
            month.Before.Length.ShouldBe((month.Start.Month - 1) * PerMonth);
            month.Before.ShouldAllBe(i => i.CompletedAt < month.Start);
            month.Targets.Length.ShouldBe(PerMonth);
            month.Targets.ShouldAllBe(i => i.CompletedAt >= month.Start && i.CompletedAt < month.Start.AddMonths(1));
        }
    }

    [Fact]
    public void TheModelOfAMonth_KnowsNothingCompletedLater()
    {
        var history = History();
        var seen = 0;

        QualityProtocol.Engine(history, TextMode.Words, [("V3", ForecastParameters.Default)], (month, model) =>
        {
            seen++;
            model.AsOf.ShouldBe(month.Start);
            model.UsableCount.ShouldBe(month.Before.Length);
            model.NewestCompletedAt!.Value.ShouldBeLessThan(month.Start);

            var inModel = model.Types.Values.SelectMany(t => t.Issues).Select(i => i.Issue.Key).Order(StringComparer.Ordinal);
            inModel.ShouldBe(month.Before.Select(i => i.Key).Order(StringComparer.Ordinal));

            // The vocabulary: the same size as that of a model that never saw the later issues, and no word of a later month.
            var alone = ClusterModelBuilder.Build(new HistorySnapshot(Guid.Empty, 1, month.Before), ForecastParameters.Default, month.Start, TextMode.Words);
            model.Dimension.ShouldBe(alone.Dimension);
            for (var later = month.Start.Month - 1; later < Months; later++)
            {
                model.Vectorize([Marker(later)], null, [], []).Vector.IsZero.ShouldBeTrue($"the word of month {later + 1} is not known in {month.Start:yyyy-MM}");
            }

            model.Vectorize([Marker(0)], null, [], []).Vector.IsZero.ShouldBeFalse("the check would prove nothing if a known word gave nothing either");
        });

        seen.ShouldBe(4);
    }

    [Fact]
    public void ChangingWhatIsCompletedInAMonthOrLater_ChangesNoForecastOfIt()
    {
        // The times of April and later are replaced: the forecasts of March and April must not move, those of May (which learn from April) must.
        var original = History();
        var changed = History((month, n) => month >= 3 ? 5000 + n : 30 + ((n % 4) * 60) + ((((month * PerMonth) + n + 1) * 17) % 50));

        static string[] Ranges(IEnumerable<QualityRow> rows, int month)
            => [.. rows.Where(r => r.Month.Month == month).Select(r => $"{r.Key} {r.Refused} {r.P15} {r.P50} {r.P85}")];

        var first = Run(original);
        var second = Run(changed);
        var firstGlobal = QualityProtocol.Global(original.Issues);
        var secondGlobal = QualityProtocol.Global(changed.Issues);
        var firstType = QualityProtocol.TypeOnly(original.Issues, ForecastParameters.Default);
        var secondType = QualityProtocol.TypeOnly(changed.Issues, ForecastParameters.Default);

        foreach (var month in new[] { 3, 4 })
        {
            Ranges(second, month).ShouldBe(Ranges(first, month));
            Ranges(secondGlobal, month).ShouldBe(Ranges(firstGlobal, month));
            Ranges(secondType, month).ShouldBe(Ranges(firstType, month));
        }

        Ranges(second, 5).ShouldNotBe(Ranges(first, 5));
        Ranges(secondGlobal, 5).ShouldNotBe(Ranges(firstGlobal, 5));
        Ranges(secondType, 5).ShouldNotBe(Ranges(firstType, 5));
    }

    [Fact]
    public void TheForecastsAndTheBatches_AreTheSameAgain_WhateverTheOrderOfTheHistory()
    {
        var history = History();
        var shuffled = new HistorySnapshot(history.ProjectId, history.IndexVersion, QualityProtocol.Typed(history.Issues.Reverse()));

        var first = Run(history);
        var again = Run(shuffled);

        Shown(again).ShouldBe(Shown(first));
        first.ShouldContain(r => !r.Refused);

        static string[] Keys(IEnumerable<SprintBatch> batches) => [.. batches.Select(b => string.Join(',', b.Tasks.Select(t => t.Key)))];
        var batches = SprintSumEvaluation.Random(first, 5, count: 20);

        Keys(SprintSumEvaluation.Random(again, 5, count: 20)).ShouldBe(Keys(batches));
        Keys(SprintSumEvaluation.Random(first, 5, count: 20, seed: 20)).ShouldNotBe(Keys(batches));
        SprintSumEvaluation.Random(again, 5, count: 20).Select(SprintSumEvaluation.Evaluate).ShouldBe(batches.Select(SprintSumEvaluation.Evaluate));
    }

    [Fact]
    public void RandomBatches_TakeTheMonthsInTurn_AndNoTaskTwiceInOne()
    {
        var rows = Rows(monthSizes: [12, 4, 7], sample: [10]);

        var batches = SprintSumEvaluation.Random(rows, 5, count: 9);

        batches.Count.ShouldBe(9);
        batches.Select(b => b.Month.Month).ShouldBe([1, 3, 1, 3, 1, 3, 1, 3, 1], "February has fewer than five forecasts");
        batches.ShouldAllBe(b => b.Tasks.Count == 5 && b.Tasks.Select(t => t.Key).Distinct().Count() == 5 && b.Tasks.All(t => t.Month == b.Month));
        SprintSumEvaluation.Random(rows, 20, count: 9).ShouldBeEmpty();
    }

    [Fact]
    public void SequentialBatches_DoNotOverlap_AndDropTheRest()
    {
        var rows = Rows(monthSizes: [12, 4, 7], sample: [10]);
        rows.Add(rows[0] with { Key = "refused", Refused = true, Sample = null });

        var batches = SprintSumEvaluation.Sequential(rows, 5);

        batches.Select(b => string.Join(',', b.Tasks.Select(t => t.Key))).ShouldBe(
            ["M1-0,M1-1,M1-2,M1-3,M1-4", "M1-5,M1-6,M1-7,M1-8,M1-9", "M3-0,M3-1,M3-2,M3-3,M3-4"]);
    }

    [Fact]
    public void Evaluate_OfConstantSamples_IsTheSumItself()
    {
        var rows = Rows(monthSizes: [5], sample: [10]);

        var outcome = SprintSumEvaluation.Evaluate(new SprintBatch(rows[0].Month, rows));

        (outcome.P15, outcome.P50, outcome.P85).ShouldBe((50, 50, 50));
        outcome.Actual.ShouldBe(50);
        outcome.NaiveSumP50.ShouldBe(50);
        outcome.InRange.ShouldBeTrue();
        outcome.AtMostP50.ShouldBeTrue();
        outcome.AtMostP85.ShouldBeTrue();
        outcome.AtMostNaive.ShouldBeTrue();
        outcome.RatioToP50.ShouldBe(1);
        outcome.RatioToNaive.ShouldBe(1);
    }

    [Fact]
    public void Evaluate_OfSkewedSamples_HasASumAboveTheSumOfTheMedians()
    {
        // Each task takes 10 minutes three times out of four and 100 otherwise: its median is 10, the median of the sum of five is far above 50.
        var rows = Rows(monthSizes: [5], sample: [10, 10, 10, 100]);

        var outcome = SprintSumEvaluation.Evaluate(new SprintBatch(rows[0].Month, rows));

        outcome.NaiveSumP50.ShouldBe(50);
        outcome.P50.ShouldBe(140, "one long task out of five is the median outcome");
        outcome.P15.ShouldBeLessThanOrEqualTo(outcome.P50);
        outcome.P85.ShouldBeGreaterThanOrEqualTo(outcome.P50);
    }

    [Fact]
    public void LoggedBatches_HoldOnlyTasksWithALoggedTime_ByTheFilterAndByThePool()
    {
        // Months of 12 and 8 tasks; every fourth task has an estimate only.
        var rows = Rows(monthSizes: [12, 8], sample: [10])
            .Select((row, index) => index % 4 == 3 ? row with { Source = TargetSource.Estimate } : row)
            .ToList();

        var logged = SprintSumEvaluation.Logged(rows).ToList();
        logged.Count.ShouldBe(15, "9 of the first month and 6 of the second");

        SprintSumEvaluation.AllLogged(SprintSumEvaluation.Sequential(rows, 3)).Select(b => string.Join(',', b.Tasks.Select(t => t.Key)))
            .ShouldBe(["M1-0,M1-1,M1-2", "M2-0,M2-1,M2-2"], "every other block of three holds a task with an estimate only");

        var composed = SprintSumEvaluation.Sequential(logged, 5);
        composed.Select(b => string.Join(',', b.Tasks.Select(t => t.Key)))
            .ShouldBe(["M1-0,M1-1,M1-2,M1-4,M1-5", "M2-0,M2-1,M2-2,M2-4,M2-5"]);

        var random = SprintSumEvaluation.Random(logged, 7, count: 6);
        random.Count.ShouldBe(6);
        random.ShouldAllBe(b => b.Month.Month == 1, "only the first month has seven logged tasks");
        random.ShouldAllBe(b => b.Tasks.All(t => t.Source == TargetSource.Worklog));
    }

    // Tasks whose actual time and median are the first value of the sample.
    private static List<QualityRow> Rows(int[] monthSizes, int[] sample)
        => [.. monthSizes.SelectMany((size, index) => Enumerable.Range(0, size).Select(i => new QualityRow(
            $"M{index + 1}-{i}",
            new DateTimeOffset(2026, index + 1, 1, 0, 0, 0, TimeSpan.Zero),
            sample[0],
            TargetSource.Worklog,
            null,
            sample[0],
            false,
            sample[0],
            sample[0],
            sample[^1],
            Sample: sample)))];
}
