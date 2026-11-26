using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// The quality of the cluster forecast on the synthetic history DEMO (plan 14, stage F, docs/quality.md): a rolling origin over calendar
/// months. At the start of every month the model is built from what was completed before it; the issues completed in that month are
/// forecast from that model (the moment of the forecast is the start of the month, so nothing that came later is known). Five variants:
/// V0 the type only (the percentiles of the type, no clusters), V1 type and text, V2 type, text and labels, V3 everything, V4 = V3 with
/// the concepts of a deterministic stand-in for Claude (made from the themes of the demo generator, never a real request).
/// The numbers describe synthetic data and say nothing about a real project.
/// </summary>
[Collection(ForecastTestGroup.Name)]
public class ForecastQualityTests
{
    private const int FirstForecastMonthMinHistory = 60;
    private readonly ForecastFixture _fixture;

    public ForecastQualityTests(ForecastFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Row(string Variant, string Key, bool Refused, double LowTarget, double P15, double P50, double P85, double Actual, double GlobalMedian);

    private sealed record VariantReport(
        string Variant,
        int Targets,
        int Refused,
        double RefusalShare,
        double Coverage,
        double Male,
        double MedianSpread,
        double MaleOfGlobalMedian,
        IReadOnlyDictionary<string, double> ErrorByKey);

    [Trait("Category", "Quality")]
    [DockerFact]
    public async Task Quality_RollingOrigin_OnDemo_FiveVariants()
    {
        var projectId = _fixture.Demo.ProjectId;
        var provider = _fixture.Factory.Services.GetRequiredService<IHistoryProvider>();
        var full = await provider.GetAsync(projectId, Ct);
        var parameters = await _fixture.QueryAsync(db => db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.ForecastParameters).SingleAsync(Ct));

        var issues = full.Issues.Where(i => !string.IsNullOrEmpty(i.IssueType)).OrderBy(i => i.CompletedAt).ThenBy(i => i.Key, StringComparer.Ordinal).ToArray();
        var withConcepts = new HistorySnapshot(full.ProjectId, full.IndexVersion, [.. issues.Select(i => i with { Concepts = StandInConcepts(i.Tokens) })]);
        var plain = new HistorySnapshot(full.ProjectId, full.IndexVersion, issues);

        var variants = new (string Name, ForecastParameters Parameters, HistorySnapshot Snapshot, TextMode Mode)[]
        {
            ("V1", parameters with { AlphaLabels = 0, AlphaArea = 0 }, plain, TextMode.Words),
            ("V2", parameters with { AlphaArea = 0 }, plain, TextMode.Words),
            ("V3", parameters, plain, TextMode.Words),
            ("V4", parameters, withConcepts, TextMode.Claude),
        };

        var rows = new Dictionary<string, List<Row>> { ["V0"] = [], ["V1"] = [], ["V2"] = [], ["V3"] = [], ["V4"] = [] };
        var engine = new ClusterForecastEngine();

        var months = issues
            .Select(i => new DateTimeOffset(i.CompletedAt.Year, i.CompletedAt.Month, 1, 0, 0, 0, TimeSpan.Zero))
            .Distinct()
            .Order()
            .ToArray();

        var forecastMonths = 0;
        foreach (var month in months)
        {
            var before = issues.Where(i => i.CompletedAt < month).ToArray();
            var targets = issues.Where(i => i.CompletedAt >= month && i.CompletedAt < month.AddMonths(1)).ToArray();
            if (before.Length < FirstForecastMonthMinHistory || targets.Length == 0)
            {
                continue;
            }

            forecastMonths++;
            var globalMedian = MedianOf(before.Select(i => i.TargetMinutes));

            foreach (var target in targets)
            {
                rows["V0"].Add(TypeOnly(target, before, parameters, month, globalMedian));
            }

            foreach (var (name, variantParameters, snapshot, mode) in variants)
            {
                var model = ClusterModelBuilder.Build(snapshot, variantParameters, month, mode);
                foreach (var target in targets)
                {
                    var source = snapshot.Issues.Single(i => i.Id == target.Id);
                    var request = new ForecastRequest(
                        source.IssueType!,
                        source.Components,
                        source.Labels,
                        source.Tokens,
                        mode == TextMode.Claude ? source.Concepts ?? [] : null,
                        null,
                        month,
                        new HashSet<Guid>(),
                        new HashSet<Guid>());
                    var result = engine.Run(request, model, variantParameters);
                    rows[name].Add(result.Status == ForecastStatus.Ok
                        ? new Row(name, target.Key, false, 0, result.P15Minutes!.Value, result.P50Minutes!.Value, result.P85Minutes!.Value, target.TargetMinutes, globalMedian)
                        : new Row(name, target.Key, true, 0, 0, 0, 0, target.TargetMinutes, globalMedian));
                }
            }
        }

        forecastMonths.ShouldBeGreaterThanOrEqualTo(3, "the rolling origin needs several months to say anything");

        var reports = rows.ToDictionary(pair => pair.Key, pair => Report(pair.Key, pair.Value));
        var text = Render(reports, forecastMonths);
        Console.WriteLine(text);
        TestContext.Current.SendDiagnosticMessage(text);
        foreach (var (variant, report) in reports)
        {
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetTempPath(), $"planner-quality-cluster-{variant}.txt"),
                string.Create(CultureInfo.InvariantCulture, $"{Describe(report)}\n"),
                Ct);
        }

        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "planner-quality-cluster-summary.txt"), text, Ct);

        // The thresholds of the plan, for the full variant. They are never weakened here: a miss is a result to record (docs/quality.md).
        var full3 = reports["V3"];
        full3.RefusalShare.ShouldBeLessThanOrEqualTo(0.25, text);
        full3.Coverage.ShouldBeInRange(0.50, 0.90, text);
        full3.Male.ShouldBeLessThanOrEqualTo(full3.MaleOfGlobalMedian, text);
    }

    // V0: the type and nothing else. The percentiles of the times of the type (type 7, as in the engine) stand for the range.
    private static Row TypeOnly(HistoricalIssue target, HistoricalIssue[] before, ForecastParameters parameters, DateTimeOffset month, double globalMedian)
    {
        var times = before.Where(i => string.Equals(i.IssueType, target.IssueType, StringComparison.Ordinal)).Select(i => i.TargetMinutes).Order().ToArray();
        if (times.Length < parameters.NMin)
        {
            return new Row("V0", target.Key, true, 0, 0, 0, 0, target.TargetMinutes, globalMedian);
        }

        var p15 = Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, 0.15)));
        var p50 = Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, 0.50)));
        var p85 = Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, 0.85)));
        return new Row("V0", target.Key, false, 0, p15, p50, p85, target.TargetMinutes, globalMedian);
    }

    // A deterministic stand-in for the extraction by Claude: the theme of the text (found by its terms in either language) gives the same
    // concepts whatever the language, which is what a good extraction does too.
    private static IReadOnlyList<string> StandInConcepts(IReadOnlyList<string> tokens)
    {
        var words = new HashSet<string>(tokens, StringComparer.Ordinal);
        foreach (var theme in Themes.All)
        {
            if (theme.EnglishTerms.Concat(theme.UkrainianTerms).Any(term => words.Contains(term.ToLowerInvariant())))
            {
                return [theme.Name, theme.EnglishTerms[0].ToLowerInvariant(), theme.EnglishTerms[1].ToLowerInvariant()];
            }
        }

        return [];
    }

    private static double MedianOf(IEnumerable<int> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + (double)sorted[sorted.Length / 2]) / 2;
    }

    private static VariantReport Report(string variant, List<Row> rows)
    {
        var done = rows.Where(r => !r.Refused).ToArray();
        var covered = done.Count(r => r.P15 <= r.Actual && r.Actual <= r.P85);
        var errors = done.ToDictionary(r => r.Key, r => Math.Abs(Math.Log(Math.Max(r.P50, 1)) - Math.Log(r.Actual)));
        var spreads = done.Select(r => r.P85 / Math.Max(r.P15, 1)).Order().ToArray();
        return new VariantReport(
            variant,
            rows.Count,
            rows.Count - done.Length,
            rows.Count == 0 ? 0 : (double)(rows.Count - done.Length) / rows.Count,
            done.Length == 0 ? 0 : (double)covered / done.Length,
            done.Length == 0 ? 0 : errors.Values.Average(),
            spreads.Length == 0 ? 0 : spreads[spreads.Length / 2],
            done.Length == 0 ? 0 : done.Average(r => Math.Abs(Math.Log(Math.Max(r.GlobalMedian, 1)) - Math.Log(r.Actual))),
            errors);
    }

    private static string Describe(VariantReport r)
        => $"{r.Variant}: targets={r.Targets} refused={r.Refused} ({r.RefusalShare:P1}) coverage[P15,P85]={r.Coverage:F3} MALE={r.Male:F3} medianP85/P15={r.MedianSpread:F2} MALE_globalMedian={r.MaleOfGlobalMedian:F3}";

    private static string Render(Dictionary<string, VariantReport> reports, int months)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Rolling origin on the synthetic DEMO history, {months} forecast months (nominal coverage 0.70)");
        foreach (var report in reports.Values)
        {
            text.AppendLine(Describe(report));
        }

        text.AppendLine("Wilcoxon signed-rank on the absolute log errors of the median (pairs forecast by both variants; a - b, negative means a is better):");
        foreach (var (a, b) in new[] { ("V0", "V1"), ("V1", "V2"), ("V2", "V3"), ("V3", "V4"), ("V0", "V3") })
        {
            var keys = reports[a].ErrorByKey.Keys.Intersect(reports[b].ErrorByKey.Keys).Order(StringComparer.Ordinal).ToArray();
            var result = WilcoxonSignedRank.Test(
                [.. keys.Select(k => reports[a].ErrorByKey[k])],
                [.. keys.Select(k => reports[b].ErrorByKey[k])]);
            text.AppendLine(CultureInfo.InvariantCulture, $"  {a} vs {b}: pairs={result.Pairs} medianDiff={result.MedianDifference:F3} W+={result.WPlus:F1} W-={result.WMinus:F1} z={result.Z:F2} p={result.PValue:F4}");
        }

        return text.ToString();
    }
}

public class WilcoxonSignedRankTests
{
    [Fact]
    public void Test_NoDifference_HasPOne()
    {
        var a = Enumerable.Range(0, 30).Select(i => (double)i).ToArray();

        WilcoxonSignedRank.Test(a, a).PValue.ShouldBe(1);
    }

    [Fact]
    public void Test_AClearShift_IsSignificant_AndSymmetricNoiseIsNot()
    {
        var b = Enumerable.Range(0, 40).Select(i => i * 0.37).ToArray();
        var shifted = b.Select((x, i) => x + 1 + (i * 0.001)).ToArray();
        var noise = b.Select((x, i) => x + ((i % 2 == 0 ? 1 : -1) * (1 + (i * 0.01)))).ToArray();

        WilcoxonSignedRank.Test(shifted, b).PValue.ShouldBeLessThan(0.001);
        WilcoxonSignedRank.Test(noise, b).PValue.ShouldBeGreaterThan(0.5);
    }

    [Fact]
    public void Test_KnownSmallExample_RanksWithTies()
    {
        // Differences 1,1,2,3,3,3 with the signs +,-,+,+,-,+ : ranks 1.5,1.5,3,5,5,5.
        var b = new double[] { 0, 0, 0, 0, 0, 0 };
        var a = new double[] { 1, -1, 2, 3, -3, 3 };

        var result = WilcoxonSignedRank.Test(a, b);

        result.Pairs.ShouldBe(6);
        result.WPlus.ShouldBe(1.5 + 3 + 5 + 5);
        result.WMinus.ShouldBe(1.5 + 5);
        result.PValue.ShouldBe(1, "fewer than 10 pairs: the approximation is not used");
    }
}
