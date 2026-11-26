using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.Perf;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// Diagnostics on the synthetic history DEMO (docs/quality-diagnostics.md): why the cluster method does not beat the median of the type. Nothing here
/// changes the engine or a result of another test; it runs on request (<c>Category=Perf</c> or <c>PLANNER_PERF=1</c>) and writes
/// <c>%TEMP%/planner-quality-diagnostics.md</c>. The protocol of the rolling origin is that of <see cref="ForecastQualityTests"/>.
/// </summary>
[Collection(ForecastTestGroup.Name)]
[Trait("Category", "Perf")]
public class ForecastDiagnosticsTests
{
    private const int FirstForecastMonthMinHistory = 60;
    private readonly ForecastFixture _fixture;

    public ForecastDiagnosticsTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Meta(string Theme, string Language);

    private sealed record Row(bool Refused, double P15, double P50, double P85, double Actual);

    private static bool IsUkrainian(string text) => text.Any(c => c is >= 'Ѐ' and <= 'ӿ');

    [PerfFact]
    public async Task Diagnostics_OnDemo()
    {
        var projectId = _fixture.Demo.ProjectId;
        var provider = _fixture.Factory.Services.GetRequiredService<IHistoryProvider>();
        var full = await provider.GetAsync(projectId, Ct);
        var parameters = await _fixture.QueryAsync(db => db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.ForecastParameters).SingleAsync(Ct));

        var meta = new Dictionary<string, Meta>(StringComparer.Ordinal);
        foreach (var truth in Truth.Eligible("DEMO"))
        {
            meta[truth.Key] = new Meta(truth.Theme, IsUkrainian(Truth.Issue("DEMO", truth.Key).Summary) ? "uk" : "en");
        }

        var all = full.Issues.Where(i => !string.IsNullOrEmpty(i.IssueType) && meta.ContainsKey(i.Key)).OrderBy(i => i.CompletedAt).ThenBy(i => i.Key, StringComparer.Ordinal).ToArray();
        var english = all.Where(i => meta[i.Key].Language == "en").ToArray();
        var text = new StringBuilder();

        // 1. What the generator knows: the time by theme, type and language.
        text.AppendLine("## 1. Target time by theme (minutes; usable issues of DEMO)\n");
        text.AppendLine("| Theme | n | median | mean | median EN | median UK | mean EN | mean UK | median bug | median story | median task |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var group in all.GroupBy(i => meta[i.Key].Theme).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string Med(IEnumerable<HistoricalIssue> xs) => Number(Median(xs.Select(i => (double)i.TargetMinutes)));
            string Mean(IEnumerable<HistoricalIssue> xs) => Number(xs.Any() ? xs.Average(i => (double)i.TargetMinutes) : double.NaN);
            var en = group.Where(i => meta[i.Key].Language == "en").ToArray();
            var uk = group.Where(i => meta[i.Key].Language == "uk").ToArray();
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {group.Key} | {group.Count()} | {Med(group)} | {Mean(group)} | {Med(en)} | {Med(uk)} | {Mean(en)} | {Mean(uk)} | {Med(group.Where(i => i.IssueType == "bug"))} | {Med(group.Where(i => i.IssueType == "story"))} | {Med(group.Where(i => i.IssueType == "task"))} |"));
        }

        text.AppendLine("\n| Type | n | median | mean |\n|---|---|---|---|");
        foreach (var group in all.GroupBy(i => i.IssueType!).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {group.Key} | {group.Count()} | {Number(Median(group.Select(i => (double)i.TargetMinutes)))} | {Number(group.Average(i => (double)i.TargetMinutes))} |"));
        }

        text.AppendLine("\n| Language | n | median | mean |\n|---|---|---|---|");
        foreach (var group in all.GroupBy(i => meta[i.Key].Language).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {group.Key} | {group.Count()} | {Number(Median(group.Select(i => (double)i.TargetMinutes)))} | {Number(group.Average(i => (double)i.TargetMinutes))} |"));
        }

        // 2. Baselines on the same protocol.
        var protocolRows = new List<(string Name, List<Row> Rows)>
        {
            ("V0 type only (all)", Rolling(all, parameters, (t, before) => Group(before, t, parameters, i => i.IssueType!))),
            ("oracle: (type, theme)", Rolling(all, parameters, (t, before) => Group(before, t, parameters, i => i.IssueType + "|" + meta[i.Key].Theme))),
            ("oracle: (type, theme, language)", Rolling(all, parameters, (t, before) => Group(before, t, parameters, i => i.IssueType + "|" + meta[i.Key].Theme + "|" + meta[i.Key].Language))),
            ("V3 words, default weights (all)", RollingEngine(all, parameters)),
        };
        protocolRows.Add(("V0 type only (English only)", Rolling(english, parameters, (t, before) => Group(before, t, parameters, i => i.IssueType!))));
        protocolRows.Add(("oracle: (type, theme), English only", Rolling(english, parameters, (t, before) => Group(before, t, parameters, i => i.IssueType + "|" + meta[i.Key].Theme))));
        protocolRows.Add(("V3 words, default weights (English only)", RollingEngine(english, parameters)));

        text.AppendLine("\n## 2 and 5. Baselines and V3 on the rolling-origin protocol (nominal coverage 0.70)\n");
        text.AppendLine("| Variant | targets | refusals | coverage [P15,P85] | MALE | median P85/P15 |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var (name, rows) in protocolRows)
        {
            text.AppendLine(Line(name, rows));
        }

        // 3. Clusters of V3 per type, on the model of the whole history.
        text.AppendLine("\n## 3. Clusters of V3 (words, default weights), model of the whole history\n");
        text.AppendLine(ClusterTable(all, parameters, meta));

        // 4. The grid of weights.
        var grid = new[] { (0.6, 0.2, 0.2), (0.4, 0.3, 0.3), (0.2, 0.4, 0.4), (0.0, 0.5, 0.5) };
        text.AppendLine("\n## 4. Grid of weights (text, labels, area): whole DEMO; the rolling origin for Cov, MALE and refusals\n");
        text.AppendLine("| weights | K by type | purity (theme) | ARI (theme) | clusters >90 % one language | refusals | coverage | MALE |");
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (t, l, a) in grid)
        {
            var p = parameters with { AlphaText = t, AlphaLabels = l, AlphaArea = a };
            var quality = ClusterQuality(all, p, meta);
            var rows = RollingEngine(all, p);
            var done = rows.Where(r => !r.Refused).ToArray();
            text.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| ({t}, {l}, {a}) | {quality.Ks} | {quality.Purity:F3} | {quality.Ari:F3} | {quality.MonoLanguage} | {(double)(rows.Count - done.Length) / rows.Count:P1} | {Coverage(done):F3} | {Male(done):F3} |"));
        }

        text.AppendLine("\n(The same grid on the English subset)\n");
        text.AppendLine("| weights | K by type | purity (theme) | ARI (theme) | refusals | coverage | MALE |");
        text.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var (t, l, a) in grid)
        {
            var p = parameters with { AlphaText = t, AlphaLabels = l, AlphaArea = a };
            var quality = ClusterQuality(english, p, meta);
            var rows = RollingEngine(english, p);
            var done = rows.Where(r => !r.Refused).ToArray();
            text.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| ({t}, {l}, {a}) | {quality.Ks} | {quality.Purity:F3} | {quality.Ari:F3} | {(double)(rows.Count - done.Length) / rows.Count:P1} | {Coverage(done):F3} | {Male(done):F3} |"));
        }

        var result = text.ToString();
        Console.WriteLine(result);
        TestContext.Current.SendDiagnosticMessage(result);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "planner-quality-diagnostics.md"), result, Ct);
    }

    // ---- the protocol: the months of the rolling origin ---------------------------------------------------------------

    private static List<Row> Rolling(HistoricalIssue[] issues, ForecastParameters parameters, Func<HistoricalIssue, HistoricalIssue[], Row> forecast)
    {
        var rows = new List<Row>();
        foreach (var (before, targets, _) in Months(issues))
        {
            rows.AddRange(targets.Select(target => forecast(target, before)));
        }

        return rows;
    }

    private static List<Row> RollingEngine(HistoricalIssue[] issues, ForecastParameters parameters)
    {
        var engine = new ClusterForecastEngine();
        var rows = new List<Row>();
        var snapshot = new HistorySnapshot(Guid.NewGuid(), 1, issues);
        foreach (var (_, targets, month) in Months(issues))
        {
            var model = ClusterModelBuilder.Build(snapshot, parameters, month, TextMode.Words);
            foreach (var target in targets)
            {
                var request = new ForecastRequest(target.IssueType!, target.Components, target.Labels, target.Tokens, null, null, month, new HashSet<Guid>(), new HashSet<Guid>());
                var result = engine.Run(request, model, parameters);
                rows.Add(result.Status == ForecastStatus.Ok
                    ? new Row(false, result.P15Minutes!.Value, result.P50Minutes!.Value, result.P85Minutes!.Value, target.TargetMinutes)
                    : new Row(true, 0, 0, 0, target.TargetMinutes));
            }
        }

        return rows;
    }

    private static IEnumerable<(HistoricalIssue[] Before, HistoricalIssue[] Targets, DateTimeOffset Month)> Months(HistoricalIssue[] issues)
    {
        var months = issues.Select(i => new DateTimeOffset(i.CompletedAt.Year, i.CompletedAt.Month, 1, 0, 0, 0, TimeSpan.Zero)).Distinct().Order().ToArray();
        foreach (var month in months)
        {
            var before = issues.Where(i => i.CompletedAt < month).ToArray();
            var targets = issues.Where(i => i.CompletedAt >= month && i.CompletedAt < month.AddMonths(1)).ToArray();
            if (before.Length >= FirstForecastMonthMinHistory && targets.Length > 0)
            {
                yield return (before, targets, month);
            }
        }
    }

    // The percentiles of the times of the group of the target (type 7, as in the engine); a refusal below nMin.
    private static Row Group(HistoricalIssue[] before, HistoricalIssue target, ForecastParameters parameters, Func<HistoricalIssue, string> key)
    {
        var group = key(target);
        var times = before.Where(i => key(i) == group).Select(i => i.TargetMinutes).Order().ToArray();
        if (times.Length < parameters.NMin)
        {
            return new Row(true, 0, 0, 0, target.TargetMinutes);
        }

        int P(double q) => Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, q)));
        return new Row(false, P(0.15), P(0.50), P(0.85), target.TargetMinutes);
    }

    // ---- the metrics ----------------------------------------------------------------------------------------------------

    private static double Coverage(Row[] done) => done.Length == 0 ? 0 : (double)done.Count(r => r.P15 <= r.Actual && r.Actual <= r.P85) / done.Length;

    private static double Male(Row[] done) => done.Length == 0 ? 0 : done.Average(r => Math.Abs(Math.Log(Math.Max(r.P50, 1)) - Math.Log(r.Actual)));

    private static string Line(string name, IReadOnlyList<Row> rows)
    {
        var done = rows.Where(r => !r.Refused).ToArray();
        var spreads = done.Select(r => r.P85 / Math.Max(r.P15, 1)).Order().ToArray();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"| {name} | {rows.Count} | {(double)(rows.Count - done.Length) / rows.Count:P1} | {Coverage(done):F3} | {Male(done):F3} | {(spreads.Length == 0 ? 0 : spreads[spreads.Length / 2]):F2} |");
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? double.NaN : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
    }

    private static string Number(double value) => double.IsNaN(value) ? "-" : value.ToString("F0", CultureInfo.InvariantCulture);

    private sealed record Quality(string Ks, double Purity, double Ari, int MonoLanguage, int Clusters);

    private static Quality ClusterQuality(HistoricalIssue[] issues, ForecastParameters parameters, Dictionary<string, Meta> meta)
    {
        var snapshot = new HistorySnapshot(Guid.NewGuid(), 1, issues);
        var asOf = issues.Max(i => i.CompletedAt).AddTicks(1);
        var model = ClusterModelBuilder.Build(snapshot, parameters, asOf, TextMode.Words);

        var ks = new List<string>();
        var themes = new List<string>();
        var clusterIds = new List<int>();
        var mono = 0;
        var clusters = 0;
        var next = 0;
        foreach (var (type, typeModel) in model.Types.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            ks.Add($"{type}={typeModel.K}");
            foreach (var cluster in typeModel.Clusters)
            {
                var members = cluster.Members.Select(m => typeModel.Issues[m].Issue).ToArray();
                if (members.Length == 0)
                {
                    continue;
                }

                clusters++;
                var languages = members.GroupBy(i => meta[i.Key].Language).Max(g => g.Count());
                if ((double)languages / members.Length > 0.9)
                {
                    mono++;
                }

                foreach (var member in members)
                {
                    themes.Add(meta[member.Key].Theme);
                    clusterIds.Add(next);
                }

                next++;
            }
        }

        return new Quality(string.Join(", ", ks), Purity(themes, clusterIds), AdjustedRand(themes, clusterIds), mono, clusters);
    }

    private static string ClusterTable(HistoricalIssue[] issues, ForecastParameters parameters, Dictionary<string, Meta> meta)
    {
        var snapshot = new HistorySnapshot(Guid.NewGuid(), 1, issues);
        var model = ClusterModelBuilder.Build(snapshot, parameters, issues.Max(i => i.CompletedAt).AddTicks(1), TextMode.Words);
        var table = new StringBuilder();
        table.AppendLine("| type | n | chosen K | purity (theme) | ARI (theme) | clusters | clusters >90 % one language | clusters of two or fewer themes |");
        table.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (type, typeModel) in model.Types.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var themes = new List<string>();
            var ids = new List<int>();
            var mono = 0;
            var tight = 0;
            var count = 0;
            foreach (var cluster in typeModel.Clusters)
            {
                var members = cluster.Members.Select(m => typeModel.Issues[m].Issue).ToArray();
                if (members.Length == 0)
                {
                    continue;
                }

                if ((double)members.GroupBy(i => meta[i.Key].Language).Max(g => g.Count()) / members.Length > 0.9)
                {
                    mono++;
                }

                if (members.Select(i => meta[i.Key].Theme).Distinct().Count() <= 2)
                {
                    tight++;
                }

                themes.AddRange(members.Select(i => meta[i.Key].Theme));
                ids.AddRange(members.Select(_ => count));
                count++;
            }

            table.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {type} | {themes.Count} | {typeModel.K} | {Purity(themes, ids):F3} | {AdjustedRand(themes, ids):F3} | {count} | {mono} | {tight} |"));
        }

        return table.ToString();
    }

    // The share of the issues that are of the commonest theme of their cluster.
    private static double Purity(List<string> classes, List<int> clusters)
    {
        if (classes.Count == 0)
        {
            return 0;
        }

        return clusters.Zip(classes).GroupBy(pair => pair.First).Sum(g => g.GroupBy(pair => pair.Second).Max(h => h.Count())) / (double)classes.Count;
    }

    // The adjusted Rand index of the clustering against the classes.
    private static double AdjustedRand(List<string> classes, List<int> clusters)
    {
        var n = classes.Count;
        if (n < 2)
        {
            return 0;
        }

        static double Choose2(long x) => x * (x - 1) / 2.0;
        var cells = clusters.Zip(classes).GroupBy(pair => pair).Select(g => (long)g.Count()).ToArray();
        var rows = clusters.GroupBy(c => c).Select(g => (long)g.Count()).ToArray();
        var cols = classes.GroupBy(c => c).Select(g => (long)g.Count()).ToArray();
        var index = cells.Sum(Choose2);
        var sumRows = rows.Sum(Choose2);
        var sumCols = cols.Sum(Choose2);
        var expected = sumRows * sumCols / Choose2(n);
        var maximum = (sumRows + sumCols) / 2.0;
        return maximum - expected == 0 ? 0 : (index - expected) / (maximum - expected);
    }
}
