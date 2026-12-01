using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Sprints;

namespace Planner.Domain.Sprints;

/// <summary>
/// From the forecasts of a plan, in their order, to its result: which tasks take part, their sum (<see cref="SprintSumSimulator"/>) and what
/// the user's own estimates add up to. A pure function.
/// </summary>
public static class SprintComputation
{
    /// <summary>The tasks that take no part, with the reason, in the order of the plan.</summary>
    public static IReadOnlyList<SprintExcludedItem> Exclusions(IReadOnlyList<SprintCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var excluded = new List<SprintExcludedItem>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            if (ReasonToExclude(candidate) is { } reason)
            {
                excluded.Add(new SprintExcludedItem(
                    candidate.ForecastId,
                    index + 1,
                    reason,
                    reason == SprintExclusionReason.Refused ? candidate.AbstainReason : null));
            }
        }

        return excluded;
    }

    /// <summary>Whether at least one task can take part; a plan without such a task has nothing to say.</summary>
    public static bool HasForecastable(IReadOnlyList<SprintCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return candidates.Any(candidate => ReasonToExclude(candidate) is null);
    }

    /// <param name="candidates">The tasks in the order of priority; at least one of them must be able to take part.</param>
    public static SprintPlanResult Compute(IReadOnlyList<SprintCandidate> candidates, SprintPlanSettings settings, long seed)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(settings);

        var included = candidates
            .Select((candidate, index) => (Candidate: candidate, Position: index + 1))
            .Where(pair => ReasonToExclude(pair.Candidate) is null)
            .ToList();

        var sum = SprintSumSimulator.Run(new SumRequest(
            [.. included.Select(pair => new SumItem(pair.Candidate.ForecastId, pair.Candidate.SampleMinutes!))],
            settings.CapacityMinutes,
            settings.Confidence,
            settings.Iterations,
            seed));

        var items = included
            .Select((pair, index) => new SprintItemResult(
                pair.Candidate.ForecastId,
                pair.Position,
                sum.Items[index].Range.P15Minutes,
                sum.Items[index].Range.P50Minutes,
                sum.Items[index].Range.P85Minutes,
                sum.Items[index].MeanMinutes,
                sum.Items[index].VarianceShare,
                sum.Items[index].SampleSize,
                pair.Candidate.Confidence,
                pair.Candidate.UserEstimateMinutes))
            .ToList();

        var estimates = items.Where(item => item.UserEstimateMinutes is not null).Select(item => item.UserEstimateMinutes!.Value).ToList();

        return new SprintPlanResult(
            sum.Total.P15Minutes,
            sum.Total.P50Minutes,
            sum.Total.P85Minutes,
            sum.MeanMinutes,
            sum.FitProbability,
            sum.RecommendedCount,
            estimates.Count == 0 ? null : estimates.Sum(),
            estimates.Count,
            sum.Prefixes,
            items,
            Exclusions(candidates),
            sum.Distribution);
    }

    /// <summary>
    /// What a result depends on in the forecasts: for each its sample (or why it has none) and its "my estimate". Independent of the order of the
    /// tasks. A plan whose hash is no longer that of its forecasts is stale (docs/DATABASE.md, 4.14: <c>params_hash</c>).
    /// </summary>
    public static string InputHash(IReadOnlyList<SprintCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var text = new StringBuilder();
        foreach (var candidate in candidates.OrderBy(candidate => candidate.ForecastId))
        {
            var sample = ReasonToExclude(candidate) switch
            {
                null => SprintSumSimulator.SampleHash(candidate.SampleMinutes!),
                SprintExclusionReason.Refused => "refused",
                _ => "unavailable",
            };

            text.Append(CultureInfo.InvariantCulture, $"{candidate.ForecastId:N}|{sample}|{candidate.UserEstimateMinutes}\n");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static SprintExclusionReason? ReasonToExclude(SprintCandidate candidate)
    {
        if (candidate.Status != ForecastStatus.Ok)
        {
            return SprintExclusionReason.Refused;
        }

        return candidate.SampleMinutes is { Count: > 0 } ? null : SprintExclusionReason.SampleUnavailable;
    }
}
