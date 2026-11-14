using System.Diagnostics;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

public class SimpleEnginePerfTest
{
    private static readonly string[] Types = ["story", "bug", "task"];

    [Fact]
    public void Run_TenThousandIssues_TakesUnderOneSecond()
    {
        var random = new Random(7);
        var words = Enumerable.Range(0, 300).Select(i => $"word{i:000}").ToArray();
        var issues = Enumerable.Range(0, 10_000).Select(i => Issue(
            $"P-{i:00000}",
            type: Types[random.Next(Types.Length)],
            components: [$"c{random.Next(12)}"],
            labels: [$"l{random.Next(20)}", $"l{random.Next(20)}"],
            complexity: random.Next(1, 11),
            tokens: [.. Enumerable.Range(0, 25).Select(_ => words[random.Next(words.Length)])],
            daysBeforeAsOf: 1 + (i % 700),
            activeMinutes: 20 + random.Next(2000))).ToList();
        var history = Snapshot(issues);
        var request = Request("story", ["c3"], ["l4"], 5, [.. words.Take(25)], estimate: 300);
        var engine = new SimpleForecastEngine(SimpleEngineSettings.Default);

        engine.Run(request, history, ForecastParameters.Default); // warms the JIT up; the threshold is generous anyway

        var watch = Stopwatch.StartNew();
        var result = engine.Run(request, history, ForecastParameters.Default);
        watch.Stop();

        result.Analogs.Count.ShouldBeGreaterThan(0);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }
}
