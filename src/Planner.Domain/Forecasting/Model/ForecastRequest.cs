namespace Planner.Domain.Forecasting.Model;

/// <summary>
/// What is asked: the features of a new issue (already normalized by <see cref="Issues.FeatureNormalizer"/>) and what the user has done
/// to the analogs. <see cref="AsOf"/> is the moment of the forecast: only issues completed strictly before it can be analogs.
/// </summary>
public sealed record ForecastRequest(
    string? IssueType,
    IReadOnlySet<string> Components,
    IReadOnlySet<string> Labels,
    int? Complexity,
    IReadOnlySet<string> Tokens,
    int? UserEstimateMinutes,
    DateTimeOffset AsOf,
    IReadOnlySet<Guid> Excluded,
    IReadOnlyDictionary<Guid, WeightHint> Hints,
    IReadOnlySet<Guid> Forced);
