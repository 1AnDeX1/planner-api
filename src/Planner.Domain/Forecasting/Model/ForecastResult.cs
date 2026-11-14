namespace Planner.Domain.Forecasting.Model;

/// <summary>One reason an analog is similar; <see cref="Value"/> is the shared component, label, terms or the complexity of the analog.</summary>
public sealed record SimilarityReason(SimilarityReasonCode Code, string? Value);

/// <summary>How much each feature added to the distance (they add up to it); null when the feature was skipped.</summary>
public sealed record FeatureContribution(double? Type, double? Labels, double? Components, double? Complexity, double? Text);

/// <summary>An analog of the forecast, including the ones the user excluded (weight 0).</summary>
public sealed record AnalogResult(
    Guid IssueId,
    int Rank,
    double Distance,
    double Similarity,
    double Weight,
    bool Excluded,
    bool AddedManually,
    WeightHint Hint,
    int ActiveMinutes,
    int? OriginalEstimateMinutes,
    DateTimeOffset CompletedAt,
    IReadOnlyList<SimilarityReason> WhySimilar,
    FeatureContribution Contribution);

/// <summary>One of the nearest issues, shown with a refusal.</summary>
public sealed record NearestIssue(
    Guid IssueId,
    int Rank,
    double Distance,
    double Similarity,
    int ActiveMinutes,
    int? OriginalEstimateMinutes,
    DateTimeOffset CompletedAt);

public sealed record RiskAssessment(double ExceedProbability, RiskLevel Level);

// Fields for the real engine of a later plan. They are declared now so that the shape of ForecastResult does not change;
// the primitive engine leaves them empty.
public sealed record MethodEstimate(double P50Minutes, double Sigma, double? NEff);

public sealed record ForecastBreakdown(MethodEstimate MethodA, MethodEstimate? MethodB, double Kappa, double? TauDays);

public sealed record CalibrationInfo(bool Applied, double? QHat, int? SampleSize);

/// <summary>
/// The answer of an engine. For a refusal (<see cref="ForecastStatus.Abstained"/>) there are no percentiles, source, confidence or
/// risk and no analogs; <see cref="Nearest"/> lists up to 5 issues for <c>TooFewIssues</c> and <c>SpreadTooLarge</c>.
/// </summary>
public sealed record ForecastResult(
    ForecastStatus Status,
    AbstainReason? AbstainReason,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    ForecastSource? Source,
    Confidence? Confidence,
    double? Z,
    double EffectiveAnalogCount,
    double? MeanSimilarity,
    RiskAssessment? Risk,
    int UsableIssueCount,
    IReadOnlyList<AnalogResult> Analogs,
    IReadOnlyList<NearestIssue> Nearest,
    ForecastBreakdown? Breakdown,
    CalibrationInfo Calibration,
    string Engine,
    string ModelVersion,
    double NominalCoverage);
