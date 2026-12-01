using Planner.Domain.Issues;

namespace Planner.Domain.Forecasting.Model;

/// <summary>The cosines of the three blocks between the new issue and an analog; a block that is empty on either side gives 0.</summary>
public sealed record BlockSimilarity(double Text, double Labels, double Area);

/// <summary>An analog of the forecast, including the ones the user excluded (they do not count).</summary>
public sealed record AnalogResult(
    Guid IssueId,
    int Rank,
    double Similarity,
    BlockSimilarity WhySimilar,
    bool Excluded,
    bool AddedManually,
    int TargetMinutes,
    int? OriginalEstimateMinutes,
    DateTimeOffset CompletedAt,
    TargetSource TargetSource = TargetSource.Worklog);

/// <summary>One of the nearest issues of the type, shown with a refusal.</summary>
public sealed record NearestIssue(
    Guid IssueId,
    int Rank,
    double Similarity,
    int TargetMinutes,
    int? OriginalEstimateMinutes,
    DateTimeOffset CompletedAt,
    TargetSource TargetSource = TargetSource.Worklog);

public sealed record RiskAssessment(double ExceedProbability, RiskLevel Level);

/// <summary>The cluster the issue was assigned to: its size, the cosine to its centre, and whether the two nearest clusters were merged.</summary>
public sealed record ClusterInfo(int Size, double Similarity, bool Merged);

/// <summary>
/// The answer of an engine. For a refusal (<see cref="ForecastStatus.Abstained"/>) there are no percentiles, confidence, risk, cluster
/// or analogs; <see cref="Nearest"/> lists up to 5 issues for <c>TooFewIssues</c>.
/// </summary>
/// <param name="AnalogCount">The issues the percentiles are made of (the cluster minus the excluded plus the added); 0 when there was no cluster.</param>
/// <param name="TextModeUsed">The space the text was compared in; the fallback reason (if any) is added by the caller that chose the model.</param>
/// <param name="Concepts">The concepts of the new issue, when the model is in the mode <c>claude</c>.</param>
/// <param name="SampleMinutes">
/// The times the percentiles were made of (all <see cref="AnalogCount"/> of them, not only the analogs shown), in ascending order; null for a
/// refusal. Kept with the forecast, because the sum of a sprint plan draws from it (docs/forecasting.md).
/// </param>
public sealed record ForecastResult(
    ForecastStatus Status,
    AbstainReason? AbstainReason,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    ForecastSource? Source,
    Confidence? Confidence,
    RiskAssessment? Risk,
    int AnalogCount,
    ClusterInfo? Cluster,
    TextMode TextModeUsed,
    TextFallbackReason? TextFallback,
    IReadOnlyList<string>? Concepts,
    IReadOnlyList<AnalogResult> Analogs,
    IReadOnlyList<NearestIssue> Nearest,
    string Engine,
    string ModelVersion,
    double NominalCoverage,
    IReadOnlyList<int>? SampleMinutes = null);
