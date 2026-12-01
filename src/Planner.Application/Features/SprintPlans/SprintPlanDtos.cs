using Planner.Domain.Forecasting.Model;
using Planner.Domain.Sprints;

namespace Planner.Application.Features.SprintPlans;

/// <summary>The chance that the first <paramref name="Count"/> tasks of the sum (the last of them is <paramref name="ForecastId"/>) fit into the capacity.</summary>
public sealed record SprintPrefixDto(Guid ForecastId, int Count, double PFit);

/// <summary>
/// A task of the sum on its own, from its sample: the range, the mean, its share of the variance of the sum and the confidence of its forecast.
/// <c>Position</c> counts all the tasks of the plan, the excluded ones too.
/// </summary>
public sealed record SprintItemDto(
    Guid ForecastId,
    int Position,
    int P15Minutes,
    int P50Minutes,
    int P85Minutes,
    double MeanMinutes,
    double VarianceShare,
    int SampleSize,
    Confidence? Confidence,
    int? UserEstimateMinutes);

/// <summary>A task that takes no part: <c>refused</c> (the forecast is a refusal, <c>abstainReason</c> says why) or <c>sampleUnavailable</c> (calculate the forecast again).</summary>
public sealed record SprintExcludedDto(Guid ForecastId, int Position, SprintExclusionReason Reason, AbstainReason? AbstainReason);

/// <summary>The share of outcomes in which the sum takes at most <paramref name="Minutes"/>.</summary>
public sealed record SprintDistributionPointDto(int Minutes, double Probability);

/// <summary>
/// The sum of the tasks: its range, mean and chance to fit into the capacity (<c>pFit</c>), the chance for every prefix in the order of priority
/// (<c>pFitPrefix</c>), the longest prefix that reaches the confidence (<c>recommendedCount</c>), the users' own estimates added up, the tasks one by
/// one, the excluded ones and points of the distribution of the sum for a chart.
/// </summary>
public sealed record SprintPlanResultDto(
    int P15Minutes,
    int P50Minutes,
    int P85Minutes,
    double MeanMinutes,
    double PFit,
    int RecommendedCount,
    int? HumanEstimateSumMinutes,
    int ItemsWithHumanEstimate,
    IReadOnlyList<SprintPrefixDto> PFitPrefix,
    IReadOnlyList<SprintItemDto> Items,
    IReadOnlyList<SprintExcludedDto> Excluded,
    IReadOnlyList<SprintDistributionPointDto> Distribution);

/// <summary>
/// A saved plan. <c>ForecastIds</c> are in the order of priority. <c>IsStale</c>: a forecast of the plan has changed since <c>ComputedAt</c> (its
/// sample or your estimate), so <c>Result</c> is no longer that of the forecasts; calculate the plan again.
/// </summary>
public sealed record SprintPlanDto(
    Guid Id,
    Guid ProjectId,
    string Name,
    int CapacityMinutes,
    double Confidence,
    int Iterations,
    IReadOnlyList<Guid> ForecastIds,
    bool IsStale,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ComputedAt,
    SprintPlanResultDto Result);

/// <summary>What a plan of these tasks would answer; nothing is saved.</summary>
public sealed record SprintPlanPreviewDto(int CapacityMinutes, double Confidence, int Iterations, SprintPlanResultDto Result);

public sealed record SprintPlanListItemDto(
    Guid Id,
    string Name,
    int CapacityMinutes,
    double Confidence,
    int ItemCount,
    int P50Minutes,
    int P85Minutes,
    double PFit,
    int RecommendedCount,
    bool IsStale,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ComputedAt);

internal static class SprintPlanMapper
{
    public static SprintPlanResultDto Map(SprintPlanResult result) => new(
        result.P15Minutes,
        result.P50Minutes,
        result.P85Minutes,
        result.MeanMinutes,
        result.FitProbability,
        result.RecommendedCount,
        result.HumanEstimateSumMinutes,
        result.ItemsWithHumanEstimate,
        [.. result.Prefixes.Select(prefix => new SprintPrefixDto(prefix.ForecastId, prefix.Count, prefix.FitProbability))],
        [.. result.Items.Select(item => new SprintItemDto(
            item.ForecastId,
            item.Position,
            item.P15Minutes,
            item.P50Minutes,
            item.P85Minutes,
            item.MeanMinutes,
            item.VarianceShare,
            item.SampleSize,
            item.Confidence,
            item.UserEstimateMinutes))],
        Map(result.Excluded),
        [.. result.Distribution.Select(point => new SprintDistributionPointDto(point.Minutes, point.Probability))]);

    public static IReadOnlyList<SprintExcludedDto> Map(IReadOnlyList<SprintExcludedItem> excluded)
        => [.. excluded.Select(item => new SprintExcludedDto(item.ForecastId, item.Position, item.Reason, item.AbstainReason))];

    public static SprintPlanDto Map(SprintPlan plan, bool isStale) => new(
        plan.Id,
        plan.ProjectId,
        plan.Name,
        plan.CapacityMinutes,
        plan.Confidence,
        plan.Iterations,
        plan.ForecastIds,
        isStale,
        plan.CreatedAt,
        plan.UpdatedAt,
        plan.ComputedAt,
        Map(plan.Result));
}
