namespace Planner.Domain.Forecasting.Model;

/// <summary>
/// What is asked: the features of a new issue (already normalized by <see cref="Issues.FeatureNormalizer"/>) and what the user has done
/// to the analogs. <see cref="AsOf"/> is the moment of the forecast: only issues completed strictly before it can be analogs.
/// </summary>
/// <param name="IssueType">The type is a hard filter: only completed issues of exactly this type are compared. Blank means no history.</param>
/// <param name="Tokens">The words of the title and the description, repeats kept.</param>
/// <param name="Concepts">
/// The concepts of the new issue. Must be given exactly when the model compares by concepts: the vector of the new issue and the model must
/// be in the same space.
/// </param>
public sealed record ForecastRequest(
    string IssueType,
    IReadOnlySet<string> Components,
    IReadOnlySet<string> Labels,
    IReadOnlyList<string> Tokens,
    IReadOnlyList<string>? Concepts,
    int? UserEstimateMinutes,
    DateTimeOffset AsOf,
    IReadOnlySet<Guid> Excluded,
    IReadOnlySet<Guid> Forced);
