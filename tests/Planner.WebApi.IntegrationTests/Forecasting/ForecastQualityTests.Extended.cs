using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sprints;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// The further measurements of plan 19 (docs/quality.md), on the same history, months and forecasts as the table of plan 14: block A (pinball
/// loss and interval score, bootstrap intervals, the estimate of a person, the two feature variants, <c>epsBorder</c>) and block B (the
/// reliability of the sum of a sprint plan). They report and hold no threshold: a number is a result, whatever it is.
/// Each writes a file <c>%TEMP%/planner-quality-*.txt</c>. Synthetic data: it says nothing about a real project.
/// </summary>
public partial class ForecastQualityTests
{
    /// <summary>The further values of <c>epsBorder</c>, fixed before the first run (the default, 0.05, is measured with them).</summary>
    private static readonly double[] EpsBorderValues = [0.0, 0.05, 0.10, 0.20];

    [Trait("Category", "Quality")]
    [Trait("Plan", "19")]
    [DockerFact]
    public async Task Quality_BlockA_AdditionalMetrics()
    {
        var (full, parameters) = await DemoAsync();
        parameters.ShouldBe(ForecastParameters.Default, "the figures of the document are those of the default parameters");
        var rows = FiveVariants(full, parameters);
        rows["B0"] = QualityProtocol.Global(QualityProtocol.Typed(full.Issues));
        var text = Header("Block A: further metrics", full);

        text.AppendLine("Coverage and MALE, each variant on the tasks it forecast (95 % bootstrap intervals; \"months\": whole months resampled)");
        text.AppendLine("| Variant | targets | forecast | refusals | coverage [P15, P85] | MALE | months | coverage, months resampled |");
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var name in new[] { "V0", "V1", "V2", "V3", "V4", "B0" })
        {
            var done = Done(rows[name]);
            var byMonth = name is "V0" or "V3" or "B0" ? MonthCell(done, r => r.Month, Hit, $"month:coverage:{name}") : "—";
            text.AppendLine(Invariant(
                $"| {name} | {rows[name].Count} | {done.Length} | {(double)(rows[name].Count - done.Length) / rows[name].Count:P1} | {MeanCell(done, Hit, $"coverage:{name}")} | {MeanCell(done, r => r.LogError, $"male:{name}")} | {done.Select(r => r.Month).Distinct().Count()} | {byMonth} |"));
        }

        text.AppendLine();
        text.AppendLine("Paired differences a − b on the tasks both forecast (MALE and p: negative means a is better)");
        text.AppendLine("| a − b | pairs | ΔMALE | Δcoverage | median difference of the log errors | Wilcoxon p | ΔMALE, months resampled | Δcoverage, months resampled |");
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (a, b) in new[] { ("V0", "V1"), ("V1", "V2"), ("V2", "V3"), ("V3", "V4"), ("V0", "V3"), ("B0", "V3"), ("B0", "V0") })
        {
            var pairs = Pairs(rows[a], rows[b]);
            var wilcoxon = Wilcoxon(pairs, r => r.LogError);
            var key = (a, b) is ("V0", "V3") or ("B0", "V3");
            var maleByMonth = key ? MonthCell(pairs, p => p.A.Month, p => p.A.LogError - p.B.LogError, $"month:dmale:{a}-{b}") : "—";
            var coverageByMonth = key ? MonthCell(pairs, p => p.A.Month, p => Hit(p.A) - Hit(p.B), $"month:dcoverage:{a}-{b}") : "—";
            text.AppendLine(Invariant(
                $"| {a} − {b} | {pairs.Length} | {DifferenceCell(pairs, r => r.LogError, $"dmale:{a}-{b}")} | {DifferenceCell(pairs, Hit, $"dcoverage:{a}-{b}")} | {wilcoxon.MedianDifference:F3} | {wilcoxon.PValue:F4} | {maleByMonth} | {coverageByMonth} |"));
        }

        var losses = new (string Name, Func<QualityRow, double> Of, string Label)[]
        {
            ("pinball 0.15", r => QualityMetrics.Pinball(0.15, r.Actual, r.P15), "pinball15"),
            ("pinball 0.50", r => QualityMetrics.Pinball(0.50, r.Actual, r.P50), "pinball50"),
            ("pinball 0.85", r => QualityMetrics.Pinball(0.85, r.Actual, r.P85), "pinball85"),
            ("interval score", r => QualityMetrics.IntervalScore(r.P15, r.P85, r.Actual), "interval"),
        };

        var common = rows["V3"].Where(r => !r.Refused).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (title, filter, tag) in new (string, Func<QualityRow, bool>, string)[]
        {
            ("Losses in minutes (smaller is better), each on the tasks it forecast", _ => true, "own"),
            ("Losses in minutes on the same tasks: those V3 forecast", r => common.Contains(r.Key), "common"),
        })
        {
            text.AppendLine();
            text.AppendLine(title);
            text.AppendLine("| Variant | n | pinball 0.15 | pinball 0.50 | pinball 0.85 | interval score [P15, P85] |");
            text.AppendLine("|---|---|---|---|---|---|");
            foreach (var name in new[] { "V0", "V3", "B0" })
            {
                var done = Done(rows[name]).Where(filter).ToArray();
                text.AppendLine(Invariant(
                    $"| {name} | {done.Length} | {string.Join(" | ", losses.Select(l => MeanCell(done, l.Of, $"{l.Label}:{tag}:{name}", "F1")))} |"));
            }
        }

        text.AppendLine();
        text.AppendLine("Paired differences of the losses in minutes, a − b (negative means a is better); p of Wilcoxon on the losses of the tasks");
        text.AppendLine("| a − b | pairs | loss | mean difference | median difference | Wilcoxon p |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var (a, b) in new[] { ("V0", "V3"), ("B0", "V3"), ("B0", "V0") })
        {
            var pairs = Pairs(rows[a], rows[b]);
            foreach (var loss in losses)
            {
                var wilcoxon = Wilcoxon(pairs, loss.Of);
                text.AppendLine(Invariant(
                    $"| {a} − {b} | {pairs.Length} | {loss.Name} | {DifferenceCell(pairs, loss.Of, $"d{loss.Label}:{a}-{b}", "F1")} | {wilcoxon.MedianDifference:F1} | {wilcoxon.PValue:F4} |"));
            }
        }

        rows["B0"].Count.ShouldBe(rows["V0"].Count);
        rows["V3"].Count.ShouldBe(rows["V0"].Count);
        await PublishAsync("planner-quality-metrics.txt", text);
    }

    [Trait("Category", "Quality")]
    [Trait("Plan", "19")]
    [DockerFact]
    public async Task Quality_BlockA_HumanEstimate()
    {
        var (full, parameters) = await DemoAsync();
        parameters.ShouldBe(ForecastParameters.Default);
        var snapshot = ProtocolSnapshot(full);
        var planner = QualityProtocol.Engine(snapshot, TextMode.Words, [("V3", parameters)])["V3"];

        var all = QualityProtocol.Human(planner);
        var subset = planner.Where(r => r.HasFactAndEstimate && !r.Refused).ToArray();
        var human = QualityProtocol.Human(subset).ToArray();
        var global = QualityProtocol.Global(snapshot.Issues).ToDictionary(r => r.Key);
        var baseline = subset.Select(r => global[r.Key]).ToArray();

        var text = Header("Block A: B1, the estimate of a person", full);
        text.AppendLine(Invariant($"Tasks of the protocol: {planner.Count}; with a logged time and an estimate > 0: {all.Count}; of them forecast by V3 (compared): {subset.Length}; refused by V3: {all.Count - subset.Length}."));
        if (subset.Length < QualityMetrics.MinCell)
        {
            text.AppendLine(Invariant($"n = {subset.Length}, мало даних"));
            await PublishAsync("planner-quality-human.txt", text);
            return;
        }

        text.AppendLine();
        text.AppendLine("| Point forecast | n | median relative error | MALE | pinball 0.50, minutes | median forecast / actual |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var (name, forecasts) in new[] { ("B1: the estimate of a person", human), ("V3: P50 of Planner", subset), ("B0: global median", baseline) })
        {
            text.AppendLine(Invariant(
                $"| {name} | {forecasts.Length} | {MedianCell(forecasts, r => QualityMetrics.RelativeError(r.P50, r.Actual), $"relative:{name}")} | {MeanCell(forecasts, r => r.LogError, $"male:b1:{name}")} | {MeanCell(forecasts, r => QualityMetrics.Pinball(0.50, r.Actual, r.P50), $"pinball50:b1:{name}", "F1")} | {MedianCell(forecasts, r => r.P50 / r.Actual, $"bias:{name}")} |"));
        }

        // Pairs of the same task: (the person, the other).
        text.AppendLine();
        text.AppendLine("Against the estimate of a person, task by task (closer = smaller |forecast − actual|)");
        text.AppendLine("| Compared | n | closer than the person | the person closer | equal | median relative error, difference (other − person) | MALE, difference | Wilcoxon p (relative errors) | Wilcoxon p (log errors) |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var (name, other) in new[] { ("V3", subset), ("B0", baseline) })
        {
            var pairs = human.Zip(other, (person, forecast) => (A: forecast, B: person)).ToArray();
            pairs.ShouldAllBe(p => p.A.Key == p.B.Key);
            static double Distance(QualityRow r) => Math.Abs(r.P50 - r.Actual);
            static double Relative(QualityRow r) => QualityMetrics.RelativeError(r.P50, r.Actual);

            var medians = Bootstrap.Of(
                pairs,
                sample => QualityMetrics.Median(sample.Select(p => Relative(p.A))) - QualityMetrics.Median(sample.Select(p => Relative(p.B))),
                $"dmedianrelative:{name}-B1");
            text.AppendLine(Invariant(
                $"| {name} | {pairs.Length} | {MeanCell(pairs, p => Distance(p.A) < Distance(p.B) ? 1 : 0, $"closer:{name}")} | {MeanCell(pairs, p => Distance(p.A) > Distance(p.B) ? 1 : 0, $"farther:{name}")} | {pairs.Count(p => Distance(p.A) == Distance(p.B))} | {Cell(medians, "F3")} | {DifferenceCell(pairs, r => r.LogError, $"dmale:{name}-B1")} | {Wilcoxon(pairs, Relative).PValue:F4} | {Wilcoxon(pairs, r => r.LogError).PValue:F4} |"));
        }

        await PublishAsync("planner-quality-human.txt", text);
    }

    [Trait("Category", "Quality")]
    [Trait("Plan", "19")]
    [DockerFact]
    public async Task Quality_BlockA_FeatureVariants()
    {
        var (creationFull, parameters) = await DemoAsync();
        parameters.ShouldBe(ForecastParameters.Default);
        var finalFull = await _fixture.Factory.Services.GetRequiredService<IHistoryProvider>().GetAsync(_fixture.Demo.ProjectId, FeatureVariant.Final, Ct);
        finalFull.Variant.ShouldBe(FeatureVariant.Final);

        var creation = ProtocolSnapshot(creationFull);
        var final = ProtocolSnapshot(finalFull);

        // The same issues, times and moments; only the features may differ.
        final.Issues.Select(i => (i.Id, i.CompletedAt, i.TargetMinutes)).ShouldBe(creation.Issues.Select(i => (i.Id, i.CompletedAt, i.TargetMinutes)));
        var different = creation.Issues.Zip(final.Issues).Count(pair => !SameFeatures(pair.First, pair.Second));

        var rows = new Dictionary<string, List<QualityRow>>
        {
            ["V3 creation"] = QualityProtocol.Engine(creation, TextMode.Words, [("V3", parameters)])["V3"],
            ["V3 final (optimistic)"] = QualityProtocol.Engine(final, TextMode.Words, [("V3", parameters)])["V3"],
        };

        var text = Header("Block A: the feature variants creation and final", creationFull);
        text.AppendLine(Invariant($"Issues of the protocol: {creation.Issues.Count}; whose features (type, labels, components, words) differ between the variants: {different}."));
        text.AppendLine("Every target is forecast with the features of the same variant as the history. The figures of final are optimistic: the final text of a target holds what is known only after the work.");
        text.AppendLine();
        AppendVariantTable(text, rows, "variant");

        var pairs = Pairs(rows["V3 final (optimistic)"], rows["V3 creation"]);
        var changed = pairs.Count(p => (p.A.P15, p.A.P50, p.A.P85) != (p.B.P15, p.B.P50, p.B.P85));
        var refusalsDiffer = rows["V3 creation"].Zip(rows["V3 final (optimistic)"]).Count(pair => pair.First.Refused != pair.Second.Refused);
        var wilcoxon = Wilcoxon(pairs, r => r.LogError);
        text.AppendLine();
        text.AppendLine(Invariant($"final − creation: pairs {pairs.Length}; tasks with another range {changed}; tasks refused by one variant only {refusalsDiffer}; ΔMALE {DifferenceCell(pairs, r => r.LogError, "dmale:final-creation")}; Δcoverage {DifferenceCell(pairs, Hit, "dcoverage:final-creation")}; Wilcoxon p {wilcoxon.PValue:F4}."));

        await PublishAsync("planner-quality-variants.txt", text);
    }

    [Trait("Category", "Quality")]
    [Trait("Plan", "19")]
    [DockerFact]
    public async Task Quality_BlockA_EpsBorder()
    {
        var (full, parameters) = await DemoAsync();
        parameters.ShouldBe(ForecastParameters.Default);
        EpsBorderValues.ShouldContain(parameters.EpsBorder);

        static string Name(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);
        var runs = QualityProtocol.Engine(
            ProtocolSnapshot(full),
            TextMode.Words,
            [.. EpsBorderValues.Select(value => (Name(value), parameters with { EpsBorder = value }))]);

        var text = Header("Block A: epsBorder (the full method, V3; one model per month for all values)", full);
        AppendVariantTable(text, runs, "epsBorder");

        var standard = runs[Name(parameters.EpsBorder)];
        text.AppendLine();
        text.AppendLine("Paired differences against the default (0.05) on the tasks both forecast (negative ΔMALE: the other value is better)");
        text.AppendLine("| epsBorder − 0.05 | pairs | ΔMALE | Δcoverage | Wilcoxon p |");
        text.AppendLine("|---|---|---|---|---|");
        foreach (var value in EpsBorderValues.Where(v => v != parameters.EpsBorder))
        {
            var pairs = Pairs(runs[Name(value)], standard);
            text.AppendLine(Invariant(
                $"| {Name(value)} − 0.05 | {pairs.Length} | {DifferenceCell(pairs, r => r.LogError, $"dmale:eps{Name(value)}")} | {DifferenceCell(pairs, Hit, $"dcoverage:eps{Name(value)}")} | {Wilcoxon(pairs, r => r.LogError).PValue:F4} |"));
        }

        runs[Name(0.0)].ShouldAllBe(r => !r.Merged, "with a border of 0 two clusters are never taken together");
        await PublishAsync("planner-quality-epsborder.txt", text);
    }

    [Trait("Category", "Quality")]
    [Trait("Plan", "19")]
    [DockerFact]
    public async Task Quality_BlockB_SprintSum()
    {
        var (full, parameters) = await DemoAsync();
        parameters.ShouldBe(ForecastParameters.Default);
        var rows = QualityProtocol.Engine(ProtocolSnapshot(full), TextMode.Words, [("V3", parameters)])["V3"];
        var done = Done(rows);
        var perMonth = done.GroupBy(r => r.Month).Select(g => g.Count()).Order().ToArray();

        var text = Header("Block B: the sum of a sprint (V3 forecasts, SprintSumSimulator)", full);
        text.AppendLine(Invariant(
            $"Forecasts used (ok): {done.Length} of {rows.Count}; months: {perMonth.Length}; forecasts per month: {perMonth[0]} to {perMonth[^1]}. Iterations {SprintPlanRules.DefaultIterations}, seed of the sum {SprintPlanRules.DefaultSeed}, seed of the batches {SprintSumEvaluation.BatchSeed}."));
        text.AppendLine(Invariant(
            $"Actual times of these tasks: logged {done.Count(r => r.Source == TargetSource.Worklog)}, the estimate only (no worklog) {done.Count(r => r.Source == TargetSource.Estimate)}."));
        text.AppendLine();
        text.AppendLine("Pools: \"all\" is every ok forecast; \"logged batches\" are the batches of \"all\" whose tasks all have a logged time; \"of logged tasks\" are batches made, by the same scheme, seed and labels, from the forecasts with a logged time only. The forecasts themselves are the same (their analogs come from the mixed history).");
        text.AppendLine("| pool | batches | n | count | months | distinct tasks | actual in [P15, P85] (≈ 0.70) | actual ≤ P50 (≈ 0.50) | actual ≤ P85 (≈ 0.85) | median actual / P50 of the sum | actual ≤ sum of the P50 | median actual / sum of the P50 | in [P15, P85], months resampled | ≤ P50, months resampled |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");

        var logged = SprintSumEvaluation.Logged(rows).ToArray();
        foreach (var pool in new[] { "all", "logged batches", "of logged tasks" })
        {
            foreach (var kind in new[] { "random", "sequential" })
            {
                foreach (var size in SprintSumEvaluation.Sizes)
                {
                    IEnumerable<QualityRow> source = pool == "of logged tasks" ? logged : rows;
                    var batches = kind == "random" ? SprintSumEvaluation.Random(source, size) : SprintSumEvaluation.Sequential(source, size);
                    if (pool == "logged batches")
                    {
                        batches = SprintSumEvaluation.AllLogged(batches);
                    }

                    var outcomes = batches.Select(b => (b.Month, Sum: SprintSumEvaluation.Evaluate(b))).ToArray();
                    var months = batches.Select(b => b.Month).Distinct().Count();
                    var tasks = batches.SelectMany(b => b.Tasks).Select(t => t.Key).Distinct().Count();
                    var label = $"{kind}:{size}";

                    text.AppendLine(Invariant(
                        $"| {pool} | {kind} | {size} | {outcomes.Length} | {months} | {tasks} | {MeanCell(outcomes, o => o.Sum.InRange ? 1 : 0, $"sum-range:{label}")} | {MeanCell(outcomes, o => o.Sum.AtMostP50 ? 1 : 0, $"sum-p50:{label}")} | {MeanCell(outcomes, o => o.Sum.AtMostP85 ? 1 : 0, $"sum-p85:{label}")} | {MedianCell(outcomes, o => o.Sum.RatioToP50, $"sum-ratio:{label}")} | {MeanCell(outcomes, o => o.Sum.AtMostNaive ? 1 : 0, $"sum-naive:{label}")} | {MedianCell(outcomes, o => o.Sum.RatioToNaive, $"sum-naive-ratio:{label}")} | {MonthCell(outcomes, o => o.Month, o => o.Sum.InRange ? 1 : 0, $"month:sum-range:{label}")} | {MonthCell(outcomes, o => o.Month, o => o.Sum.AtMostP50 ? 1 : 0, $"month:sum-p50:{label}")} |"));

                    batches.ShouldAllBe(b => b.Tasks.Count == size && b.Tasks.All(t => t.Month == b.Month) && b.Tasks.Select(t => t.Key).Distinct().Count() == size);
                    if (pool != "all")
                    {
                        batches.ShouldAllBe(b => b.Tasks.All(t => t.Source == TargetSource.Worklog));
                    }

                    if (kind == "random" && pool != "logged batches")
                    {
                        batches.Count.ShouldBe(SprintSumEvaluation.RandomBatches);
                    }
                }
            }
        }

        await PublishAsync("planner-quality-sprint-sum.txt", text);
    }

    // ---- the cells of the tables --------------------------------------------------------------------------------------

    private static bool SameFeatures(HistoricalIssue a, HistoricalIssue b)
        => a.IssueType == b.IssueType
            && a.Labels.SetEquals(b.Labels)
            && a.Components.SetEquals(b.Components)
            && a.Tokens.SequenceEqual(b.Tokens);

    private static void AppendVariantTable(StringBuilder text, Dictionary<string, List<QualityRow>> runs, string column)
    {
        text.AppendLine(Invariant($"| {column} | targets | forecast | refusals | two clusters merged | coverage [P15, P85] | MALE | median P85/P15 |"));
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (name, rows) in runs)
        {
            var done = Done(rows);
            var spreads = done.Select(r => r.P85 / Math.Max(r.P15, 1)).Order().ToArray();
            text.AppendLine(Invariant(
                $"| {name} | {rows.Count} | {done.Length} | {(double)(rows.Count - done.Length) / rows.Count:P1} | {(done.Length == 0 ? 0 : (double)done.Count(r => r.Merged) / done.Length):P1} | {MeanCell(done, Hit, $"coverage:{column}:{name}")} | {MeanCell(done, r => r.LogError, $"male:{column}:{name}")} | {(spreads.Length == 0 ? 0 : spreads[spreads.Length / 2]):F2} |"));
        }
    }

    private static StringBuilder Header(string title, HistorySnapshot history)
    {
        var months = QualityProtocol.Months(QualityProtocol.Typed(history.Issues));
        var text = new StringBuilder();
        text.AppendLine(title);
        text.AppendLine(Invariant(
            $"Synthetic DEMO history; model {ClusterForecastEngine.Version}; rolling origin, {months.Count} forecast months ({months[0].Start:yyyy-MM} to {months[^1].Start:yyyy-MM}); default parameters; 95 % percentile bootstrap, B = {Bootstrap.Replicates}, seed {Bootstrap.Seed}; a cell with fewer than {QualityMetrics.MinCell} items is not computed."));
        text.AppendLine();
        return text;
    }

    private static async Task PublishAsync(string file, StringBuilder text)
    {
        var result = text.ToString();
        Console.WriteLine(result);
        TestContext.Current.SendDiagnosticMessage(result);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), file), result, Ct);
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    private static QualityRow[] Done(IEnumerable<QualityRow> rows) => [.. rows.Where(r => !r.Refused)];

    private static double Hit(QualityRow row) => row.Covered ? 1 : 0;

    // The tasks both forecast, in the order of the first list: A of the first, B of the second.
    private static (QualityRow A, QualityRow B)[] Pairs(IEnumerable<QualityRow> a, IEnumerable<QualityRow> b)
    {
        var other = Done(b).ToDictionary(r => r.Key, StringComparer.Ordinal);
        return [.. Done(a).Where(r => other.ContainsKey(r.Key)).Select(r => (r, other[r.Key]))];
    }

    private static WilcoxonSignedRank.Result Wilcoxon((QualityRow A, QualityRow B)[] pairs, Func<QualityRow, double> of)
        => WilcoxonSignedRank.Test([.. pairs.Select(p => of(p.A))], [.. pairs.Select(p => of(p.B))]);

    private static string Cell(Estimate e, string format)
        => e.N < QualityMetrics.MinCell
            ? Invariant($"n = {e.N}, мало даних")
            : $"{e.Value.ToString(format, CultureInfo.InvariantCulture)} [{e.Low.ToString(format, CultureInfo.InvariantCulture)}, {e.High.ToString(format, CultureInfo.InvariantCulture)}]";

    private static string MeanCell<T>(IReadOnlyList<T> items, Func<T, double> of, string label, string format = "F3")
        => items.Count < QualityMetrics.MinCell
            ? Invariant($"n = {items.Count}, мало даних")
            : Cell(Bootstrap.Of<double>([.. items.Select(of)], Bootstrap.Mean, label), format);

    private static string MedianCell<T>(IReadOnlyList<T> items, Func<T, double> of, string label, string format = "F3")
        => items.Count < QualityMetrics.MinCell
            ? Invariant($"n = {items.Count}, мало даних")
            : Cell(Bootstrap.Of<double>([.. items.Select(of)], QualityMetrics.Median, label), format);

    // The interval of the mean when whole months are resampled (the value is that of the cell beside it, so only the interval is shown).
    private static string MonthCell<T>(IReadOnlyList<T> items, Func<T, DateTimeOffset> monthOf, Func<T, double> of, string label)
    {
        if (items.Count < QualityMetrics.MinCell)
        {
            return Invariant($"n = {items.Count}, мало даних");
        }

        var values = items.Select(item => (Month: monthOf(item), Value: of(item))).ToArray();
        var estimate = Bootstrap.ByMonth(values, v => v.Month, sample => sample.Average(v => v.Value), label);
        return Invariant($"[{estimate.Low:F3}, {estimate.High:F3}]");
    }

    // The mean of a − b over the pairs, which is the difference of the two means; the pairs are resampled whole.
    private static string DifferenceCell((QualityRow A, QualityRow B)[] pairs, Func<QualityRow, double> of, string label, string format = "F3")
        => MeanCell(pairs, p => of(p.A) - of(p.B), label, format);
}
