using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// One task of the rolling origin and what one variant said about it. For a refusal the three numbers are 0 and there is no sample. A point
/// forecast (the estimate of a person) has the same number three times.
/// </summary>
/// <param name="Actual">The target time of the issue (logged, or its estimate when nothing was logged: see <see cref="Source"/>).</param>
/// <param name="GlobalMedian">The median of all issues completed before the month.</param>
/// <param name="Merged">The engine took the two nearest clusters together.</param>
/// <param name="Sample">The times the percentiles were made of, ascending (the engine only).</param>
internal sealed record QualityRow(
    string Key,
    DateTimeOffset Month,
    int Actual,
    TargetSource Source,
    int? HumanEstimate,
    double GlobalMedian,
    bool Refused,
    double P15,
    double P50,
    double P85,
    bool Merged = false,
    IReadOnlyList<int>? Sample = null)
{
    public bool Covered => P15 <= Actual && Actual <= P85;

    public double LogError => QualityMetrics.LogError(P50, Actual);

    /// <summary>The subset of the human baseline: a logged time (the fact) and an estimate above zero.</summary>
    public bool HasFactAndEstimate => Source == TargetSource.Worklog && HumanEstimate is > 0;
}

/// <summary>A forecast month: what was completed before it, and what was completed in it.</summary>
internal sealed record ProtocolMonth(DateTimeOffset Start, HistoricalIssue[] Before, HistoricalIssue[] Targets);

/// <summary>
/// The rolling origin over calendar months (UTC) of docs/quality.md. At the start of a month the model is built from what was completed
/// before it; the issues completed in that month are forecast from that model, at the moment of the start of the month. The first forecast
/// month is the first with at least <see cref="MinHistory"/> issues before it. Every variant and baseline goes through these months.
/// </summary>
internal static class QualityProtocol
{
    public const int MinHistory = 60;

    /// <summary>The issues of the protocol: the typed ones, by completion time and key.</summary>
    public static HistoricalIssue[] Typed(IEnumerable<HistoricalIssue> issues)
        => [.. issues.Where(i => !string.IsNullOrEmpty(i.IssueType)).OrderBy(i => i.CompletedAt).ThenBy(i => i.Key, StringComparer.Ordinal)];

    public static IReadOnlyList<ProtocolMonth> Months(IReadOnlyList<HistoricalIssue> issues)
    {
        var starts = issues
            .Select(i => new DateTimeOffset(i.CompletedAt.UtcDateTime.Year, i.CompletedAt.UtcDateTime.Month, 1, 0, 0, 0, TimeSpan.Zero))
            .Distinct()
            .Order();

        var months = new List<ProtocolMonth>();
        foreach (var start in starts)
        {
            var before = issues.Where(i => i.CompletedAt < start).ToArray();
            var targets = issues.Where(i => i.CompletedAt >= start && i.CompletedAt < start.AddMonths(1)).ToArray();
            if (before.Length >= MinHistory && targets.Length > 0)
            {
                months.Add(new ProtocolMonth(start, before, targets));
            }
        }

        return months;
    }

    /// <summary>V0: the type and nothing else. The percentiles of the times of the type (type 7, rounded as in the engine) stand for the range.</summary>
    public static List<QualityRow> TypeOnly(IReadOnlyList<HistoricalIssue> issues, ForecastParameters parameters)
    {
        var rows = new List<QualityRow>();
        foreach (var month in Months(issues))
        {
            var globalMedian = MedianOfTimes(month.Before);
            foreach (var target in month.Targets)
            {
                var times = month.Before
                    .Where(i => string.Equals(i.IssueType, target.IssueType, StringComparison.Ordinal))
                    .Select(i => i.TargetMinutes)
                    .Order()
                    .ToArray();

                rows.Add(times.Length < parameters.NMin
                    ? Refusal(month, target, globalMedian)
                    : Answer(month, target, globalMedian, Rounded(times, 0.15), Rounded(times, 0.50), Rounded(times, 0.85)));
            }
        }

        return rows;
    }

    /// <summary>
    /// B0: the percentiles of the times of <b>all</b> issues completed before the month, whatever their type (not rounded, so its median is
    /// the "global median" of the earlier tables).
    /// </summary>
    public static List<QualityRow> Global(IReadOnlyList<HistoricalIssue> issues)
    {
        var rows = new List<QualityRow>();
        foreach (var month in Months(issues))
        {
            var times = month.Before.Select(i => i.TargetMinutes).Order().ToArray();
            var (p15, p50, p85) = (Percentile.Compute(times, 0.15), Percentile.Compute(times, 0.50), Percentile.Compute(times, 0.85));
            var globalMedian = MedianOfTimes(month.Before);
            rows.AddRange(month.Targets.Select(target => Answer(month, target, globalMedian, p15, p50, p85)));
        }

        return rows;
    }

    /// <summary>
    /// The engine over the months: one model per month, built from the whole <paramref name="snapshot"/> at the start of the month (the builder
    /// takes what was completed before it), then every run over the targets of the month, with the features the snapshot holds. The runs may
    /// differ only in parameters the model does not read.
    /// </summary>
    /// <param name="onModel">Sees the model of every month (the leak test).</param>
    public static Dictionary<string, List<QualityRow>> Engine(
        HistorySnapshot snapshot,
        TextMode mode,
        IReadOnlyList<(string Name, ForecastParameters Parameters)> runs,
        Action<ProtocolMonth, ClusterModel>? onModel = null)
    {
        var first = runs[0].Parameters;
        if (runs.Any(r => (r.Parameters.AlphaText, r.Parameters.AlphaLabels, r.Parameters.AlphaArea, r.Parameters.NCl, r.Parameters.Seed)
            != (first.AlphaText, first.AlphaLabels, first.AlphaArea, first.NCl, first.Seed)))
        {
            throw new ArgumentException("Runs that share a model must not differ in a parameter of the model.", nameof(runs));
        }

        var engine = new ClusterForecastEngine();
        var result = runs.ToDictionary(r => r.Name, _ => new List<QualityRow>());
        foreach (var month in Months(snapshot.Issues))
        {
            var model = ClusterModelBuilder.Build(snapshot, first, month.Start, mode);
            onModel?.Invoke(month, model);
            var globalMedian = MedianOfTimes(month.Before);
            foreach (var (name, parameters) in runs)
            {
                foreach (var target in month.Targets)
                {
                    var request = new ForecastRequest(
                        target.IssueType!,
                        target.Components,
                        target.Labels,
                        target.Tokens,
                        mode == TextMode.Claude ? target.Concepts ?? [] : null,
                        null,
                        month.Start,
                        new HashSet<Guid>(),
                        new HashSet<Guid>());
                    var answer = engine.Run(request, model, parameters);
                    result[name].Add(answer.Status == ForecastStatus.Ok
                        ? Answer(month, target, globalMedian, answer.P15Minutes!.Value, answer.P50Minutes!.Value, answer.P85Minutes!.Value) with
                        {
                            Merged = answer.Cluster!.Merged,
                            Sample = answer.SampleMinutes,
                        }
                        : Refusal(month, target, globalMedian));
                }
            }
        }

        return result;
    }

    /// <summary>B1: the original estimate of the issue as a point forecast, on the tasks with a logged time and an estimate above zero.</summary>
    public static List<QualityRow> Human(IEnumerable<QualityRow> rows)
        => [.. rows.Where(r => r.HasFactAndEstimate).Select(r => r with
        {
            Refused = false,
            P15 = r.HumanEstimate!.Value,
            P50 = r.HumanEstimate!.Value,
            P85 = r.HumanEstimate!.Value,
            Merged = false,
            Sample = null,
        })];

    private static QualityRow Answer(ProtocolMonth month, HistoricalIssue target, double globalMedian, double p15, double p50, double p85)
        => new(target.Key, month.Start, target.TargetMinutes, target.TargetSource, target.OriginalEstimateMinutes, globalMedian, false, p15, p50, p85);

    private static QualityRow Refusal(ProtocolMonth month, HistoricalIssue target, double globalMedian)
        => new(target.Key, month.Start, target.TargetMinutes, target.TargetSource, target.OriginalEstimateMinutes, globalMedian, true, 0, 0, 0);

    private static int Rounded(int[] times, double q) => Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, q)));

    private static double MedianOfTimes(IEnumerable<HistoricalIssue> issues) => QualityMetrics.Median(issues.Select(i => (double)i.TargetMinutes));
}
