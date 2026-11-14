using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Similarity;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Projects;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>
/// The primitive engine: weighted analogs and nothing statistical (docs/forecasting.md, ADR 0008). It is a pure function without state,
/// so one instance serves all threads. Of <see cref="ForecastParameters"/> it uses only <c>K</c>, <c>NMin</c>, <c>WMax</c>, <c>Omega</c>,
/// <c>RiskMediumFrom</c> and <c>RiskHighFrom</c>. The reference implementation is <c>tests/fixtures/simple/simple_engine_ref.py</c>.
/// </summary>
public sealed class SimpleForecastEngine(SimpleEngineSettings settings) : IForecastEngine
{
    public const string EngineName = "simple";
    public const string Version = "simple-1.0";
    public const double NominalCoverage = 0.70;

    /// <summary>How many nearest issues a refusal shows.</summary>
    public const int NearestCount = 5;

    private const double LowQuantile = 0.15;
    private const double MiddleQuantile = 0.50;
    private const double HighQuantile = 0.85;

    public SimpleEngineSettings Settings { get; } = settings ?? throw new ArgumentNullException(nameof(settings));

    public ForecastResult Run(ForecastRequest request, HistorySnapshot history, ForecastParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(parameters);

        // Step 1. The pool: only issues completed strictly before the moment of the forecast, in a total order, so that the result does
        // not depend on the order of the snapshot.
        var pool = new List<Candidate>();
        foreach (var issue in history.Issues)
        {
            if (issue.CompletedAt < request.AsOf)
            {
                pool.Add(new Candidate(issue, GowerDistance.Compute(request, issue, parameters.Omega)));
            }
        }

        pool.Sort(CompareRank);
        if (pool.Count == 0)
        {
            return Abstain(AbstainReason.NoHistory, 0, []);
        }

        // Step 3. Excluded issues leave the active pool: excluding too many ends in a refusal.
        var active = pool.Where(candidate => !request.Excluded.Contains(candidate.Issue.Id)).ToList();
        if (active.Count == 0 || active.Count < parameters.NMin)
        {
            return Abstain(AbstainReason.TooFewIssues, active.Count, Nearest(active));
        }

        // Step 4. The selection counts; what is shown also keeps the excluded issues that would have been in the top.
        var selected = new HashSet<Guid>(active.Take(parameters.K).Select(candidate => candidate.Issue.Id));
        foreach (var candidate in active)
        {
            if (request.Forced.Contains(candidate.Issue.Id))
            {
                selected.Add(candidate.Issue.Id);
            }
        }

        var shownIds = new HashSet<Guid>(selected);
        foreach (var candidate in pool.Take(parameters.K))
        {
            shownIds.Add(candidate.Issue.Id);
        }

        var shown = pool.Where(candidate => shownIds.Contains(candidate.Issue.Id)).ToList();

        // Step 5. Weights, summed in the order of the shown list.
        var raw = new double[shown.Count];
        var total = 0.0;
        for (var i = 0; i < shown.Count; i++)
        {
            if (selected.Contains(shown[i].Issue.Id))
            {
                raw[i] = Math.Max(1.0 - shown[i].Gower.Distance, Settings.MinWeight) * Factor(HintOf(request, shown[i].Issue.Id));
                total += raw[i];
            }
        }

        var normalized = new double[shown.Count];
        var sumOfSquares = 0.0;
        for (var i = 0; i < shown.Count; i++)
        {
            if (selected.Contains(shown[i].Issue.Id))
            {
                normalized[i] = raw[i] / total;
                sumOfSquares += raw[i] * raw[i];
            }
        }

        var effectiveCount = total * total / sumOfSquares;

        // Step 6. Quantiles of the selected issues.
        var weighted = new List<WeightedValue>();
        for (var i = 0; i < shown.Count; i++)
        {
            if (selected.Contains(shown[i].Issue.Id))
            {
                weighted.Add(new WeightedValue(shown[i].Issue.ActiveMinutes, i + 1, normalized[i]));
            }
        }

        var quantiles = WeightedQuantile.Compute(weighted, [LowQuantile, MiddleQuantile, HighQuantile]);
        var p15 = Math.Max(1, WeightedQuantile.RoundHalfAwayFromZero(quantiles[0]));
        var p50 = Math.Max(1, WeightedQuantile.RoundHalfAwayFromZero(quantiles[1]));
        var p85 = Math.Max(1, WeightedQuantile.RoundHalfAwayFromZero(quantiles[2]));
        p15 = Math.Min(p15, p50);
        p85 = Math.Max(p85, p50);

        // Step 7. A range that wide says nothing.
        if ((double)p85 / Math.Max(p15, 1) > parameters.WMax)
        {
            return Abstain(AbstainReason.SpreadTooLarge, active.Count, Nearest(active));
        }

        // Step 8. Confidence.
        var meanSimilarity = 0.0;
        for (var i = 0; i < shown.Count; i++)
        {
            if (selected.Contains(shown[i].Issue.Id))
            {
                meanSimilarity += normalized[i] * (1.0 - shown[i].Gower.Distance);
            }
        }

        var confidence =
            effectiveCount >= Settings.HighNEff && meanSimilarity >= Settings.HighMeanSimilarity ? Confidence.High
            : effectiveCount >= Settings.MediumNEff && meanSimilarity >= Settings.MediumMeanSimilarity ? Confidence.Medium
            : Confidence.Low;

        // Step 9. The risk of exceeding the user's own estimate.
        RiskAssessment? risk = null;
        if (request.UserEstimateMinutes is { } estimate)
        {
            var exceed = 0.0;
            for (var i = 0; i < shown.Count; i++)
            {
                if (selected.Contains(shown[i].Issue.Id))
                {
                    var minutes = shown[i].Issue.ActiveMinutes;
                    exceed += normalized[i] * (minutes > estimate ? 1.0 : minutes == estimate ? 0.5 : 0.0);
                }
            }

            // The weights are normalized in floating point, so their sum can be 1.0000000000000002; a probability is never above 1.
            exceed = Math.Clamp(exceed, 0.0, 1.0);

            var level = exceed < parameters.RiskMediumFrom ? RiskLevel.Low
                : exceed < parameters.RiskHighFrom ? RiskLevel.Medium
                : RiskLevel.High;
            risk = new RiskAssessment(exceed, level);
        }

        // Step 10. The analogs, with the reasons they are similar.
        var analogs = new List<AnalogResult>(shown.Count);
        for (var i = 0; i < shown.Count; i++)
        {
            var issue = shown[i].Issue;
            analogs.Add(new AnalogResult(
                issue.Id,
                i + 1,
                shown[i].Gower.Distance,
                1.0 - shown[i].Gower.Distance,
                selected.Contains(issue.Id) ? normalized[i] : 0.0,
                request.Excluded.Contains(issue.Id),
                request.Forced.Contains(issue.Id),
                HintOf(request, issue.Id),
                issue.ActiveMinutes,
                issue.OriginalEstimateMinutes,
                issue.CompletedAt,
                SimilarityReasons.Explain(request, issue),
                shown[i].Gower.Contribution));
        }

        return new ForecastResult(
            ForecastStatus.Ok,
            null,
            p15,
            p50,
            p85,
            ForecastSource.Simple,
            confidence,
            Z: null,
            effectiveCount,
            meanSimilarity,
            risk,
            active.Count,
            analogs,
            [],
            Breakdown: null,
            new CalibrationInfo(false, null, null),
            EngineName,
            Version,
            NominalCoverage);
    }

    private static ForecastResult Abstain(AbstainReason reason, int usableIssueCount, IReadOnlyList<NearestIssue> nearest)
        => new(
            ForecastStatus.Abstained,
            reason,
            null,
            null,
            null,
            Source: null,
            Confidence: null,
            Z: null,
            EffectiveAnalogCount: 0,
            MeanSimilarity: null,
            Risk: null,
            usableIssueCount,
            [],
            nearest,
            Breakdown: null,
            new CalibrationInfo(false, null, null),
            EngineName,
            Version,
            NominalCoverage);

    private static IReadOnlyList<NearestIssue> Nearest(List<Candidate> active)
        => [.. active.Take(NearestCount).Select((candidate, index) => new NearestIssue(
            candidate.Issue.Id,
            index + 1,
            candidate.Gower.Distance,
            1.0 - candidate.Gower.Distance,
            candidate.Issue.ActiveMinutes,
            candidate.Issue.OriginalEstimateMinutes,
            candidate.Issue.CompletedAt))];

    private static WeightHint HintOf(ForecastRequest request, Guid issueId)
        => request.Hints.GetValueOrDefault(issueId, WeightHint.Normal);

    private static double Factor(WeightHint hint) => hint switch
    {
        WeightHint.Less => 0.5,
        WeightHint.More => 2.0,
        _ => 1.0,
    };

    // Distance ascending, then the newest first, then by key (ordinal); the id only makes the order total for equal keys.
    private static int CompareRank(Candidate left, Candidate right)
    {
        var byDistance = left.Gower.Distance.CompareTo(right.Gower.Distance);
        if (byDistance != 0)
        {
            return byDistance;
        }

        var byTime = right.Issue.CompletedAt.CompareTo(left.Issue.CompletedAt);
        if (byTime != 0)
        {
            return byTime;
        }

        var byKey = string.CompareOrdinal(left.Issue.Key, right.Issue.Key);
        return byKey != 0 ? byKey : left.Issue.Id.CompareTo(right.Issue.Id);
    }

    private readonly record struct Candidate(HistoricalIssue Issue, GowerResult Gower);
}
