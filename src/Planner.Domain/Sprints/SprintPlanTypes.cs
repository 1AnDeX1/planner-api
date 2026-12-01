using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Sprints;

namespace Planner.Domain.Sprints;

/// <summary>The limits and defaults of a sprint plan (docs/DATABASE.md, 4.14).</summary>
public static class SprintPlanRules
{
    public const double DefaultConfidence = 0.85;
    public const int DefaultIterations = 10_000;
    public const int MinIterations = 2_000;
    public const int MaxIterations = 50_000;
    public const int MaxItems = 50;
    public const int MaxNameLength = 200;

    /// <summary>
    /// The base seed of the simulation. One for every plan, so that a preview and the plan saved from the same tasks answer the same; it is kept
    /// with the plan (<c>sprint_plan.seed</c>), and a plan is calculated again with its own.
    /// </summary>
    public const long DefaultSeed = 42;

    /// <summary>The chances of fitting a user may ask for.</summary>
    public static IReadOnlyList<double> Confidences { get; } = [0.5, 0.7, 0.85, 0.95];
}

/// <summary>What the user asks of a plan besides its tasks.</summary>
public sealed record SprintPlanSettings(int CapacityMinutes, double Confidence, int Iterations);

/// <summary>A forecast as far as a plan needs it. The project and the owner let the domain refuse a forecast of somebody else.</summary>
/// <param name="SampleMinutes">The times the range was made of, in ascending order; null for a refusal and for forecasts saved before plan 16.</param>
public sealed record SprintCandidate(
    Guid ForecastId,
    Guid ProjectId,
    Guid? OwnerUserId,
    ForecastStatus Status,
    AbstainReason? AbstainReason,
    IReadOnlyList<int>? SampleMinutes,
    int? UserEstimateMinutes,
    Confidence? Confidence);

/// <summary>Why a task of a plan takes no part in the sum.</summary>
public enum SprintExclusionReason
{
    /// <summary>The forecast is a refusal: it has no range.</summary>
    Refused,

    /// <summary>The forecast was saved without its sample (before plan 16); calculating it again gives it one.</summary>
    SampleUnavailable,
}

/// <param name="Position">The place of the task among all the tasks asked for (from 1).</param>
/// <param name="AbstainReason">The reason of the refusal, for <see cref="SprintExclusionReason.Refused"/>.</param>
public sealed record SprintExcludedItem(Guid ForecastId, int Position, SprintExclusionReason Reason, AbstainReason? AbstainReason);

/// <summary>A task that takes part in the sum, with what it is on its own.</summary>
public sealed record SprintItemResult(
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

/// <summary>The computed answer of a plan: kept with a saved plan and returned by a preview.</summary>
/// <param name="HumanEstimateSumMinutes">The sum of "my estimate" over the tasks of the sum that have one; null when none has.</param>
/// <param name="Prefixes">The chance of fitting for the first 1, 2, … tasks of the sum, in the order of priority.</param>
public sealed record SprintPlanResult(
    int P15Minutes,
    int P50Minutes,
    int P85Minutes,
    double MeanMinutes,
    double FitProbability,
    int RecommendedCount,
    int? HumanEstimateSumMinutes,
    int ItemsWithHumanEstimate,
    IReadOnlyList<PrefixFit> Prefixes,
    IReadOnlyList<SprintItemResult> Items,
    IReadOnlyList<SprintExcludedItem> Excluded,
    IReadOnlyList<DistributionPoint> Distribution);
