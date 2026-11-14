using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Features.Forecasts;

// Wire shapes of a forecast (contract C7). Enumerations are written as camelCase strings, durations are minutes,
// numbers are not rounded: the client formats them.

/// <summary>What the user described; the same for every revision.</summary>
public sealed record ForecastInputDto(
    string Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? Complexity,
    int? UserEstimateMinutes);

public sealed record ForecastRiskDto(double ExceedProbability, RiskLevel Level);

public sealed record ForecastCalibrationDto(bool Applied, double? QHat, int? SampleSize);

public sealed record ForecastMethodDto(double P50Minutes, double Sigma, double? NEff);

/// <summary>Reserved for the real engine of a later plan; null for the primitive engine.</summary>
public sealed record ForecastBreakdownDto(ForecastMethodDto MethodA, ForecastMethodDto? MethodB, double Kappa, double? TauDays);

public sealed record ForecastModelDto(string Engine, string Version);

public sealed record WhySimilarDto(SimilarityReasonCode Code, string? Value);

public sealed record ContributionDto(double? Type, double? Labels, double? Components, double? Complexity, double? Text);

/// <summary>An analog; never says who worked on it.</summary>
public sealed record AnalogDto(
    Guid IssueId,
    string Key,
    string Title,
    string Url,
    string? IssueType,
    int Rank,
    double Distance,
    double Similarity,
    double Weight,
    int ActiveMinutes,
    int? OriginalEstimateMinutes,
    DateTimeOffset CompletedAt,
    bool Excluded,
    Planner.Domain.Predictions.ExclusionReason? ExclusionReason,
    string? ExclusionNote,
    bool AddedManually,
    WeightHint Hint,
    IReadOnlyList<WhySimilarDto> WhySimilar,
    ContributionDto? Contribution);

public sealed record NearestIssueDto(
    Guid IssueId,
    string Key,
    string Title,
    string Url,
    int Rank,
    double Similarity,
    int ActiveMinutes,
    DateTimeOffset CompletedAt);

/// <summary>Why there is no forecast, and what there is instead. <c>RequiredIssueCount</c> is the <c>nMin</c> of the forecast's own parameters.</summary>
public sealed record ForecastAbstainDto(
    AbstainReason Reason,
    int UsableIssueCount,
    int RequiredIssueCount,
    IReadOnlyList<NearestIssueDto> Nearest);

/// <summary>The numbers of the revision before the last recalculation ("was → now").</summary>
public sealed record ForecastPreviousDto(
    int Revision,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    RiskLevel? RiskLevel,
    double? ExceedProbability,
    ForecastSource? Source);

/// <summary>The issue of the project a forecast was linked to, once the import has seen it. Says nothing about who worked on it.</summary>
public sealed record LinkedIssueDto(Guid IssueId, string Key, string Title, string Url);

/// <summary>
/// What the linked issue really took ("plan / fact"). <c>WithinRange</c> is null for a refusal; <c>ActualToP50</c> too;
/// <c>ActualToUserEstimate</c> is null when the forecast has no estimate of the user.
/// </summary>
public sealed record ForecastActualDto(
    int ActiveMinutes,
    DateTimeOffset FilledAt,
    bool? WithinRange,
    double? ActualToP50,
    double? ActualToUserEstimate);

public sealed record ForecastDto(
    Guid Id,
    Guid ProjectId,
    int Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ForecastInputDto Input,
    ForecastStatus Status,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    ForecastSource? Source,
    Confidence? Confidence,
    double? Z,
    ForecastRiskDto? Risk,
    double EffectiveAnalogCount,
    ForecastCalibrationDto Calibration,
    ForecastBreakdownDto? Breakdown,
    ForecastModelDto Model,
    DateTimeOffset AsOf,
    double NominalCoverage,
    IReadOnlyList<AnalogDto> Analogs,
    ForecastAbstainDto? Abstain,
    ForecastPreviousDto? Previous,
    string? LinkedExternalKey,
    LinkedIssueDto? LinkedIssue,
    ForecastActualDto? Actual);

/// <summary>One row of "my forecasts".</summary>
public sealed record ForecastListItemDto(
    Guid Id,
    string Title,
    DateTimeOffset CreatedAt,
    int Revision,
    ForecastStatus Status,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    Confidence? Confidence,
    RiskLevel? RiskLevel,
    int? UserEstimateMinutes,
    string? LinkedExternalKey,
    int? ActualActiveMinutes,
    bool? WithinRange);
