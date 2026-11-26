using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Similarity;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Projects;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>
/// The forecast by clusters of similar tasks (docs/forecasting.md, ADR 0015). The type is a hard filter; the new task goes to the nearest
/// cluster of its type; the range is made of the percentiles of the cluster's times. A pure function without state, so one instance
/// serves all threads. Of <see cref="ForecastParameters"/> it uses <c>nMin</c>, <c>sMin</c>, <c>wMax</c>, <c>epsBorder</c>, <c>analogsShown</c>,
/// the trust and risk thresholds (the rest is used when the model is built).
/// </summary>
public sealed class ClusterForecastEngine : IForecastEngine
{
    public const string EngineName = "cluster";
    public const string Version = "cluster-1.0";
    public const double NominalCoverage = 0.70;

    /// <summary>How many nearest issues a refusal shows.</summary>
    public const int NearestCount = 5;

    private const double LowQuantile = 0.15;
    private const double MiddleQuantile = 0.50;
    private const double HighQuantile = 0.85;

    public ForecastResult Run(ForecastRequest request, ClusterModel model, ForecastParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(parameters);

        // Rule 9 by construction: a model that knows issues completed after the moment of the forecast must never be used for it.
        if (model.AsOf > request.AsOf)
        {
            throw new ArgumentException("The model was built for a later moment than the forecast.", nameof(model));
        }

        return Execute(request, model, parameters);
    }

    /// <summary>
    /// The same forecast with a model built from the whole history, for the backtest of "can I trust it" (docs/analytics.md): only the analogs
    /// are held to <c>CompletedAt &lt; AsOf</c>; the vocabulary, the idf and the clusters were made with later issues too, which is the documented approximation.
    /// Never used to answer a user.
    /// </summary>
    public ForecastResult RunHistorical(ForecastRequest request, ClusterModel model, ForecastParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(parameters);

        return Execute(request, model, parameters);
    }

    private static ForecastResult Execute(ForecastRequest request, ClusterModel model, ForecastParameters parameters)
    {
        // Step 1. The type is a hard filter.
        if (string.IsNullOrWhiteSpace(request.IssueType)
            || !model.Types.TryGetValue(request.IssueType, out var type)
            || type.Issues.Count == 0)
        {
            return Abstain(model, request, AbstainReason.NoHistory, 0, []);
        }

        // Step 2. The vector of the new issue, in the space of the model.
        var (blocks, vector) = model.Vectorize(request.Tokens, request.Concepts, request.Labels, request.Components);
        if (vector.IsZero || type.Clusters.Count == 0)
        {
            return Abstain(model, request, AbstainReason.NoSimilar, 0, []);
        }

        // Step 3. The nearest cluster, and the second one for the border rule.
        var scored = type.Clusters
            .Select(cluster => (Cluster: cluster, Similarity: Cosine.OfUnit(vector, cluster.Center)))
            .OrderByDescending(pair => pair.Similarity)
            .ThenBy(pair => pair.Cluster.Index)
            .ToList();

        var s1 = scored[0].Similarity;
        if (s1 < parameters.SMin)
        {
            return Abstain(model, request, AbstainReason.NoSimilar, 0, []);
        }

        var merged = scored.Count > 1 && s1 - scored[1].Similarity < parameters.EpsBorder;
        var members = new List<int>(scored[0].Cluster.Members);
        if (merged)
        {
            members.AddRange(scored[1].Cluster.Members);
        }

        var clusterSize = members.Count;

        // Step 4. The analogs: the cluster minus the excluded plus the added by hand (of the same type, completed before the moment of the forecast).
        var candidates = members
            .Select(index => type.Issues[index])
            .Where(item => item.Issue.CompletedAt < request.AsOf)
            .ToList();
        var inCluster = candidates.Select(item => item.Issue.Id).ToHashSet();
        foreach (var id in request.Forced.Order())
        {
            if (!inCluster.Contains(id) && type.Find(id) is { } extra && extra.Issue.CompletedAt < request.AsOf)
            {
                candidates.Add(extra);
                inCluster.Add(id);
            }
        }

        var ranked = candidates
            .Select(item => new Candidate(item, Cosine.OfUnit(vector, item.Vector)))
            .Order(Comparer<Candidate>.Create(CompareRank))
            .ToList();
        var active = ranked.Where(candidate => !request.Excluded.Contains(candidate.Item.Issue.Id)).ToList();

        var n = active.Count;
        if (n < parameters.NMin)
        {
            return Abstain(model, request, AbstainReason.TooFewIssues, n, Nearest(type, vector, request));
        }

        // Step 5. The percentiles of the ordered times.
        var times = active.Select(candidate => candidate.Item.Issue.TargetMinutes).Order().ToArray();
        var p15 = Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, LowQuantile)));
        var p50 = Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, MiddleQuantile)));
        var p85 = Math.Max(1, Percentile.RoundHalfAwayFromZero(Percentile.Compute(times, HighQuantile)));
        p15 = Math.Min(p15, p50);
        p85 = Math.Max(p85, p50);

        // Step 6. A range that wide says nothing.
        var ratio = (double)p85 / Math.Max(p15, 1);
        if (ratio > parameters.WMax)
        {
            return Abstain(model, request, AbstainReason.SpreadTooLarge, n, Nearest(type, vector, request));
        }

        // Step 7. Trust.
        var confidence =
            n >= parameters.TrustHighN && ratio <= parameters.TrustHighRatio ? Confidence.High
            : n >= parameters.TrustMediumN && ratio <= parameters.TrustMediumRatio ? Confidence.Medium
            : Confidence.Low;

        // Step 8. The risk of exceeding the user's own estimate (strictly above; a tie is not an overrun).
        RiskAssessment? risk = null;
        if (request.UserEstimateMinutes is { } estimate)
        {
            var exceed = (double)times.Count(minutes => minutes > estimate) / n;
            var level = exceed < parameters.RiskMediumFrom ? RiskLevel.Low
                : exceed < parameters.RiskHighFrom ? RiskLevel.Medium
                : RiskLevel.High;
            risk = new RiskAssessment(exceed, level);
        }

        // Step 9. What is shown: the closest of the analogs, the excluded ones that would have been among them, and the ones added by hand.
        var top = active.Take(parameters.AnalogsShown).Select(candidate => candidate.Item.Issue.Id).ToHashSet();
        var shownIds = new HashSet<Guid>(top);
        foreach (var candidate in ranked.Take(parameters.AnalogsShown))
        {
            shownIds.Add(candidate.Item.Issue.Id);
        }

        foreach (var id in request.Forced)
        {
            if (ranked.Any(candidate => candidate.Item.Issue.Id == id))
            {
                shownIds.Add(id);
            }
        }

        var analogs = ranked
            .Where(candidate => shownIds.Contains(candidate.Item.Issue.Id))
            .Select((candidate, index) => new AnalogResult(
                candidate.Item.Issue.Id,
                index + 1,
                candidate.Similarity,
                blocks.Against(candidate.Item.Blocks),
                request.Excluded.Contains(candidate.Item.Issue.Id),
                request.Forced.Contains(candidate.Item.Issue.Id),
                candidate.Item.Issue.TargetMinutes,
                candidate.Item.Issue.OriginalEstimateMinutes,
                candidate.Item.Issue.CompletedAt,
                candidate.Item.Issue.TargetSource))
            .ToList();

        return new ForecastResult(
            ForecastStatus.Ok,
            null,
            p15,
            p50,
            p85,
            ForecastSource.Cluster,
            confidence,
            risk,
            n,
            new ClusterInfo(clusterSize, s1, merged),
            model.TextModeUsed,
            model.FallbackReason,
            request.Concepts,
            analogs,
            [],
            EngineName,
            Version,
            NominalCoverage);
    }

    private static ForecastResult Abstain(
        ClusterModel model,
        ForecastRequest request,
        AbstainReason reason,
        int analogCount,
        IReadOnlyList<NearestIssue> nearest)
        => new(
            ForecastStatus.Abstained,
            reason,
            null,
            null,
            null,
            Source: null,
            Confidence: null,
            Risk: null,
            analogCount,
            Cluster: null,
            model.TextModeUsed,
            model.FallbackReason,
            request.Concepts,
            [],
            nearest,
            EngineName,
            Version,
            NominalCoverage);

    // The five issues of the type closest to the new one, except the excluded ones.
    private static IReadOnlyList<NearestIssue> Nearest(TypeModel type, SparseVector vector, ForecastRequest request)
        => [.. type.Issues
            .Where(item => item.Issue.CompletedAt < request.AsOf && !request.Excluded.Contains(item.Issue.Id))
            .Select(item => new Candidate(item, Cosine.OfUnit(vector, item.Vector)))
            .Order(Comparer<Candidate>.Create(CompareRank))
            .Take(NearestCount)
            .Select((candidate, index) => new NearestIssue(
                candidate.Item.Issue.Id,
                index + 1,
                candidate.Similarity,
                candidate.Item.Issue.TargetMinutes,
                candidate.Item.Issue.OriginalEstimateMinutes,
                candidate.Item.Issue.CompletedAt,
                candidate.Item.Issue.TargetSource))];

    // The closest first, then the newest, then by key (ordinal); the id only makes the order total for equal keys.
    private static int CompareRank(Candidate left, Candidate right)
    {
        var bySimilarity = right.Similarity.CompareTo(left.Similarity);
        if (bySimilarity != 0)
        {
            return bySimilarity;
        }

        var byTime = right.Item.Issue.CompletedAt.CompareTo(left.Item.Issue.CompletedAt);
        if (byTime != 0)
        {
            return byTime;
        }

        var byKey = string.CompareOrdinal(left.Item.Issue.Key, right.Item.Issue.Key);
        return byKey != 0 ? byKey : left.Item.Issue.Id.CompareTo(right.Item.Issue.Id);
    }

    private readonly record struct Candidate(ModelIssue Item, double Similarity);
}
