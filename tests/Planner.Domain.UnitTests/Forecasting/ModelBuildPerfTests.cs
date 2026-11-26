using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>Run on request only (like the other performance tests): <c>--filter-trait "Category=Perf"</c> or <c>PLANNER_PERF=1</c>.</summary>
public sealed class ModelPerfFactAttribute : FactAttribute
{
    public ModelPerfFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (Environment.GetEnvironmentVariable("PLANNER_PERF") != "1"
            && !Environment.GetCommandLineArgs().Any(argument => argument.Contains("Category=Perf", StringComparison.OrdinalIgnoreCase)))
        {
            Skip = "Performance test: run it on request, with --filter-trait \"Category=Perf\" (or PLANNER_PERF=1), on a machine that is not busy.";
        }
    }
}

/// <summary>
/// The cold build of the cluster model (<see cref="ClusterModelBuilder"/>) on synthetic histories of 10 000 and 100 000 usable issues, in two shapes:
/// several types (the usual case) and one type holding everything (the worst case: the number of clusters is chosen on a sample of that single type).
/// Three runs each, by phase; the median and the spread are written to <c>%TEMP%/planner-perf-model-build.txt</c> (docs/perf.md).
/// A checksum of the whole result (every cluster, centre and silhouette, bit by bit) says whether an optimisation changed anything.
/// The sizes can be narrowed with <c>PLANNER_PERF_SIZES=10000</c>, the shapes with <c>PLANNER_PERF_SHAPES=multi</c> or <c>single</c>.
/// </summary>
[Trait("Category", "Perf")]
public class ModelBuildPerfTests
{
    private const int Runs = 3;

    private static readonly DateTimeOffset Now = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [ModelPerfFact]
    public void ColdBuild_OnSyntheticHistories_ByPhase()
    {
        var sizes = (Environment.GetEnvironmentVariable("PLANNER_PERF_SIZES") ?? "10000,100000")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(size => int.Parse(size, CultureInfo.InvariantCulture)).ToArray();
        var shapes = (Environment.GetEnvironmentVariable("PLANNER_PERF_SHAPES") ?? "multi,single")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"Cold build of the cluster model, {Runs} runs each (ms). {Environment.ProcessorCount} logical processors, default parameters (nCl 10, alphas 0.6/0.2/0.2).");
        foreach (var size in sizes)
        {
            foreach (var shape in shapes)
            {
                var history = History(size, shape == "single" ? 1 : 3);
                var totals = new List<double>();
                var phases = new SortedDictionary<string, List<double>>(StringComparer.Ordinal);
                var checksums = new HashSet<string>(StringComparer.Ordinal);
                var clusters = 0;

                for (var run = 0; run < Runs; run++)
                {
                    GC.Collect();
                    var profile = new ModelBuildProfile(Stopwatch.GetTimestamp);
                    var started = Stopwatch.GetTimestamp();
                    var model = ClusterModelBuilder.Build(history, ForecastParameters.Default, Now, TextMode.Words, profile);
                    var total = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                    totals.Add(total);
                    foreach (var (phase, ticks) in profile.Ticks)
                    {
                        if (!phases.TryGetValue(phase, out var list))
                        {
                            phases[phase] = list = [];
                        }

                        list.Add(ticks * 1000.0 / Stopwatch.Frequency);
                    }

                    checksums.Add(Checksum(model));
                    clusters = model.Types.Values.Sum(type => type.K);
                }

                report.AppendLine(CultureInfo.InvariantCulture, $"- {size} issues, {(shape == "single" ? "one type" : "three types")}: total {Summary(totals)}; {clusters} clusters; checksum {string.Join("/", checksums)}");
                foreach (var (phase, values) in phases)
                {
                    report.AppendLine(CultureInfo.InvariantCulture, $"    {phase}: {Summary(values)}");
                }

                checksums.Count.ShouldBe(1, "the build is deterministic: every run gives the same model");
            }
        }

        var text = report.ToString();
        Console.WriteLine(text);
        TestContext.Current.SendDiagnosticMessage(text);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "planner-perf-model-build.txt"), text);
    }

    private static string Summary(List<double> values)
    {
        var sorted = values.Order().ToArray();
        return string.Create(CultureInfo.InvariantCulture, $"median {sorted[sorted.Length / 2]:F0} (min {sorted[0]:F0}, max {sorted[^1]:F0})");
    }

    // A deterministic history: 8 themes with 50 words each (25 tokens an issue, from the words of the theme), 20 labels, 8 components.
    private static HistorySnapshot History(int count, int types)
    {
        var typeNames = new[] { "story", "bug", "task" };
        var components = new[] { "api", "ui", "export", "import", "billing", "auth", "search", "reports" };
        var issues = new List<HistoricalIssue>(count);
        for (var g = 1; g <= count; g++)
        {
            var tokens = new string[25];
            for (var k = 0; k < tokens.Length; k++)
            {
                tokens[k] = "w" + (((g % 8) * 50) + (((g * 13) + (k * 7)) % 50)).ToString(CultureInfo.InvariantCulture);
            }

            var minutes = 30 + ((g * 7919) % 900);
            issues.Add(new HistoricalIssue(
                new Guid(g, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
                "PERF-" + g.ToString(CultureInfo.InvariantCulture),
                typeNames[g % types],
                new HashSet<string>(StringComparer.Ordinal) { "label" + (g % 20).ToString(CultureInfo.InvariantCulture) },
                new HashSet<string>(StringComparer.Ordinal) { components[g % 8] },
                tokens,
                null,
                Now.AddMinutes(-70.0 * g),
                minutes,
                minutes,
                TargetSource.Worklog));
        }

        return new HistorySnapshot(Guid.NewGuid(), 1, issues);
    }

    // Everything the build decides, bit by bit.
    private static string Checksum(ClusterModel model)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(long value) => hash.AppendData(BitConverter.GetBytes(value));
        void AddDouble(double value) => Add(BitConverter.DoubleToInt64Bits(value));

        Add(model.UsableCount);
        foreach (var (name, type) in model.Types)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(name));
            Add(type.K);
            foreach (var (k, score) in type.SilhouetteByK)
            {
                Add(k);
                AddDouble(score);
            }

            foreach (var objective in type.ObjectiveTrace)
            {
                AddDouble(objective);
            }

            foreach (var cluster in type.Clusters)
            {
                foreach (var member in cluster.Members)
                {
                    Add(member);
                }

                foreach (var index in cluster.Center.Indices)
                {
                    Add(index);
                }

                foreach (var value in cluster.Center.Values)
                {
                    AddDouble(value);
                }
            }

            foreach (var issue in type.Issues.Take(200))
            {
                foreach (var value in issue.Vector.Values)
                {
                    AddDouble(value);
                }
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset())[..16];
    }
}
