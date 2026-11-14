using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>
/// Properties of the engine over many random histories. The generator has a fixed seed, so a failure is reproducible;
/// the message names the history that failed.
/// </summary>
public class SimpleEnginePropertyTests
{
    private const int Histories = 200;
    private const double Tolerance = 1e-12;

    private static readonly SimpleForecastEngine Engine = new(SimpleEngineSettings.Default);

    // nMin is small so that random histories mostly produce a forecast and not a refusal.
    private static readonly ForecastParameters Parameters = ForecastParameters.Default with { NMin = 5, WMax = 100 };

    [Fact]
    public void Run_ShuffledHistory_GivesTheSameResultBitForBit()
    {
        foreach (var scenario in Scenarios())
        {
            var expected = Fingerprint(Engine.Run(scenario.Request, scenario.History, Parameters));

            var shuffled = scenario.History.Issues.OrderBy(_ => scenario.Random.Next()).ToList();
            var actual = Fingerprint(Engine.Run(scenario.Request, Snapshot(shuffled), Parameters));

            actual.ShouldBe(expected, scenario.Name);
        }
    }

    [Fact]
    public void Run_OkResult_HasOrderedPositivePercentiles()
    {
        var ok = 0;
        foreach (var scenario in Scenarios())
        {
            var result = Engine.Run(scenario.Request, scenario.History, Parameters);
            if (result.Status != ForecastStatus.Ok)
            {
                continue;
            }

            ok++;
            result.P15Minutes!.Value.ShouldBeGreaterThanOrEqualTo(1, scenario.Name);
            result.P15Minutes.Value.ShouldBeLessThanOrEqualTo(result.P50Minutes!.Value, scenario.Name);
            result.P50Minutes.Value.ShouldBeLessThanOrEqualTo(result.P85Minutes!.Value, scenario.Name);
        }

        ok.ShouldBeGreaterThan(Histories / 2, "most random histories must produce a forecast, or the property proves little");
    }

    [Fact]
    public void Run_Weights_AddUpToOne_AndAreZeroForExcluded()
    {
        foreach (var scenario in Scenarios())
        {
            var result = Engine.Run(scenario.Request, scenario.History, Parameters);
            if (result.Status != ForecastStatus.Ok)
            {
                continue;
            }

            result.Analogs.Sum(a => a.Weight).ShouldBe(1.0, Tolerance, scenario.Name);
            foreach (var analog in result.Analogs.Where(a => a.Excluded))
            {
                analog.Weight.ShouldBe(0.0, scenario.Name);
            }

            foreach (var analog in result.Analogs.Where(a => !a.Excluded))
            {
                analog.Weight.ShouldBeGreaterThan(0.0, scenario.Name);
            }
        }
    }

    [Fact]
    public void Run_EffectiveAnalogCount_IsBetweenOneAndTheNumberOfSelected()
    {
        foreach (var scenario in Scenarios())
        {
            var result = Engine.Run(scenario.Request, scenario.History, Parameters);
            if (result.Status != ForecastStatus.Ok)
            {
                continue;
            }

            var selected = result.Analogs.Count(a => !a.Excluded);
            result.EffectiveAnalogCount.ShouldBeGreaterThanOrEqualTo(1.0 - Tolerance, scenario.Name);
            result.EffectiveAnalogCount.ShouldBeLessThanOrEqualTo(selected + Tolerance, scenario.Name);
        }
    }

    [Fact]
    public void Run_IssuesCompletedAtOrAfterAsOf_ChangeNothing()
    {
        foreach (var scenario in Scenarios())
        {
            var expected = Fingerprint(Engine.Run(scenario.Request, scenario.History, Parameters));

            var future = Enumerable.Range(0, 15).Select(i => Issue(
                $"FUTURE-{i}",
                scenario.Request.IssueType,
                [.. scenario.Request.Components],
                [.. scenario.Request.Labels],
                scenario.Request.Complexity,
                [.. scenario.Request.Tokens],
                daysBeforeAsOf: -i, // i = 0 completes exactly at asOf, which is not "before"
                activeMinutes: 1));
            var actual = Fingerprint(Engine.Run(scenario.Request, Snapshot([.. scenario.History.Issues, .. future]), Parameters));

            actual.ShouldBe(expected, scenario.Name);
        }
    }

    [Fact]
    public void Run_ExcludingAnIssueOutsideTheTop_ChangesNothingButTheUsableCount()
    {
        var checkedCases = 0;
        foreach (var scenario in Scenarios())
        {
            var baseline = Engine.Run(scenario.Request, scenario.History, Parameters);
            if (baseline.Status != ForecastStatus.Ok)
            {
                continue;
            }

            // An issue of the pool that is not shown (neither in the top nor forced) and not yet excluded.
            var shown = baseline.Analogs.Select(a => a.IssueId).ToHashSet();
            var outsider = scenario.History.Issues.FirstOrDefault(i => i.CompletedAt < scenario.Request.AsOf && !shown.Contains(i.Id) && !scenario.Request.Excluded.Contains(i.Id));
            if (outsider is null)
            {
                continue;
            }

            var request = scenario.Request with { Excluded = new HashSet<Guid>(scenario.Request.Excluded) { outsider.Id } };
            var after = Engine.Run(request, scenario.History, Parameters);

            after.Status.ShouldBe(ForecastStatus.Ok, scenario.Name);
            after.UsableIssueCount.ShouldBe(baseline.UsableIssueCount - 1, scenario.Name);
            Fingerprint(after with { UsableIssueCount = 0 }).ShouldBe(Fingerprint(baseline with { UsableIssueCount = 0 }), scenario.Name);
            checkedCases++;
        }

        checkedCases.ShouldBeGreaterThan(Histories / 2);
    }

    [Fact]
    public void Run_NMinAbovePoolSize_Refuses()
    {
        foreach (var scenario in Scenarios())
        {
            var pool = scenario.History.Issues.Count(i => i.CompletedAt < scenario.Request.AsOf);
            if (pool == 0)
            {
                continue;
            }

            var result = Engine.Run(scenario.Request with { Excluded = new HashSet<Guid>() }, scenario.History, Parameters with { NMin = pool + 1 });

            result.Status.ShouldBe(ForecastStatus.Abstained, scenario.Name);
            result.AbstainReason.ShouldBe(AbstainReason.TooFewIssues, scenario.Name);
            result.UsableIssueCount.ShouldBe(pool, scenario.Name);
            result.Nearest.Count.ShouldBe(Math.Min(5, pool), scenario.Name);
            result.Nearest.Select(n => n.Rank).ShouldBe(Enumerable.Range(1, result.Nearest.Count), scenario.Name);
        }
    }

    [Theory]
    [InlineData(WeightHint.More, 2.0)]
    [InlineData(WeightHint.Less, 0.5)]
    [InlineData(WeightHint.Normal, 1.0)]
    public void Run_HintOnOneOfTwoEquallyDistantAnalogs_ScalesItsWeightExactly(WeightHint hint, double factor)
    {
        // All issues look exactly like the request: every distance is 0, so a weight differs only by its hint.
        var issues = Enumerable.Range(0, 12)
            .Select(i => Issue($"A-{i:00}", "story", ["api"], ["x"], 5, ["a", "b"], daysBeforeAsOf: 5 + i, activeMinutes: 100 + i))
            .ToList();
        var request = Request("story", ["api"], ["x"], 5, ["a", "b"], hints: new Dictionary<Guid, WeightHint> { [issues[0].Id] = hint });

        var result = Engine.Run(request, Snapshot(issues), Parameters);

        var hinted = result.Analogs.Single(a => a.IssueId == issues[0].Id);
        var plain = result.Analogs.First(a => a.IssueId != issues[0].Id);
        hinted.Hint.ShouldBe(hint);
        (hinted.Weight / plain.Weight).ShouldBe(factor, Tolerance);
    }

    [Fact]
    public void Run_ManyThreadsAtOnce_GiveTheSameResult()
    {
        var scenario = Scenarios().First(s => Engine.Run(s.Request, s.History, Parameters).Status == ForecastStatus.Ok);
        var expected = Fingerprint(Engine.Run(scenario.Request, scenario.History, Parameters));

        var results = new string[64];
        Parallel.For(0, results.Length, i => results[i] = Fingerprint(Engine.Run(scenario.Request, scenario.History, Parameters)));

        results.ShouldAllBe(result => result == expected);
    }

    private static IEnumerable<Scenario> Scenarios()
    {
        var random = new Random(20261105);
        for (var n = 0; n < Histories; n++)
        {
            var caseRandom = new Random(random.Next());
            yield return Scenario.Generate(n, caseRandom);
        }
    }

    private sealed record Scenario(string Name, ForecastRequest Request, HistorySnapshot History, Random Random)
    {
        private static readonly string[] Types = ["story", "bug", "task"];
        private static readonly string[] Components = ["api", "ui", "auth", "export", "billing", "infra"];
        private static readonly string[] Labels = ["csv", "excel", "login", "tax", "perf", "legacy", "ux", "docs"];

        private static readonly string[] Words =
            [.. Enumerable.Range(0, 40).Select(i => $"word{i:00}")];

        public static Scenario Generate(int number, Random random)
        {
            var size = random.Next(30, 121);
            var issues = new List<HistoricalIssue>(size);
            for (var i = 0; i < size; i++)
            {
                // About one issue in eight lies at or after asOf: it must never matter.
                var days = random.Next(8) == 0 ? -random.Next(0, 30) : random.Next(1, 400);
                issues.Add(new HistoricalIssue(
                    new Guid(number, (short)(i >> 8), (short)(i & 0xff), [1, 2, 3, 4, 5, 6, 7, 8]),
                    $"K-{i:0000}",
                    random.Next(10) == 0 ? null : Pick(random, Types),
                    Set(Subset(random, Labels, 0, 3)),
                    Set(Subset(random, Components, 0, 2)),
                    random.Next(6) == 0 ? null : random.Next(1, 11),
                    Set(Subset(random, Words, 3, 9)),
                    AsOf.AddDays(-days).AddMinutes(random.Next(0, 1440)),
                    random.Next(10, 5000),
                    random.Next(3) == 0 ? null : random.Next(10, 5000)));
            }

            var excluded = issues.Where(_ => random.Next(10) == 0).Select(i => i.Id).ToHashSet();
            var forced = issues.Where(_ => random.Next(15) == 0).Select(i => i.Id).ToHashSet();
            var request = ForecastBuilders.Request(
                random.Next(8) == 0 ? null : Pick(random, Types),
                Subset(random, Components, 0, 2),
                Subset(random, Labels, 0, 3),
                random.Next(5) == 0 ? null : random.Next(1, 11),
                Subset(random, Words, 2, 8),
                estimate: random.Next(4) == 0 ? null : random.Next(30, 3000),
                excluded: excluded,
                forced: forced);

            return new Scenario($"random history #{number}", request, Snapshot(issues), random);
        }

        private static string Pick(Random random, string[] values) => values[random.Next(values.Length)];

        private static string[] Subset(Random random, string[] values, int min, int max)
            => [.. values.OrderBy(_ => random.Next()).Take(random.Next(min, max + 1))];
    }
}
