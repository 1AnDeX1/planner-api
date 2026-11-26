using Planner.Domain.Forecasting.Model;

namespace Planner.Domain.Predictions;

/// <summary>Why the user excluded an analog (docs/DATABASE.md, 4.12).</summary>
public enum ExclusionReason
{
    OtherTechnology,
    Anomaly,
    TooOld,
    Other,
}

/// <summary><c>Analog</c> took part in the calculation; <c>Nearest</c> is one of the nearest issues shown with a refusal.</summary>
public enum AnalogKind
{
    Analog,
    Nearest,
}

/// <summary>How the link between a forecast and its issue was made (docs/DATABASE.md, 4.11, <c>linked_source</c>).</summary>
public enum LinkSource
{
    /// <summary>The author named the key; also the value of a forecast that is not linked.</summary>
    Manual,

    /// <summary>Planner created the issue in the tracker from the forecast (plan 15).</summary>
    Created,
}

/// <summary>What the user described. Components and labels are normalized (<see cref="Issues.FeatureNormalizer"/>) and sorted.</summary>
public sealed record PredictionInput(
    string Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? UserEstimateMinutes);

/// <summary>Why and, if the user wrote it, a note about an exclusion. The note is private to the author and never reaches the audit log.</summary>
public sealed record ExclusionInfo(ExclusionReason? Reason, string? Note);

/// <summary>The numbers of the revision that a recalculation replaced, for "was → now" (docs/DATABASE.md, 4.11, <c>previous_result</c>).</summary>
public sealed record PreviousResult(
    int Revision,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    RiskLevel? RiskLevel,
    double? ExceedProbability,
    ForecastSource? Source);
