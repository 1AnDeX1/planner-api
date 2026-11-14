namespace Planner.WebApi.Contracts.Forecasts;

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts</c>: the new issue. Only <c>title</c> is required. Components and labels are compared
/// case-insensitively and without surrounding spaces; <c>complexity</c> is 1..10; <c>userEstimateMinutes</c> is your own estimate.
/// </summary>
public sealed record CreateForecastRequest(
    string? Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string>? Components,
    IReadOnlyList<string>? Labels,
    int? Complexity,
    int? UserEstimateMinutes);

/// <summary>An analog to leave out. <c>reason</c>: <c>otherTechnology</c>, <c>anomaly</c>, <c>tooOld</c> or <c>other</c> (camelCase, like every value of the API).</summary>
public sealed record ExcludedAnalogRequest(Guid IssueId, string? Reason, string? Note);

/// <summary>A weight hint for an analog: <c>less</c> (x0.5), <c>normal</c> (x1) or <c>more</c> (x2).</summary>
public sealed record WeightHintRequest(Guid IssueId, string? Hint);

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts/{forecastId}/recalculate</c>: the <b>complete</b> state of what you did to the analogs.
/// Whatever is missing is empty: an empty body cancels all earlier actions. <c>userEstimateMinutes</c> missing means "no estimate".
/// </summary>
public sealed record RecalculateForecastRequest(
    IReadOnlyList<ExcludedAnalogRequest>? Excluded,
    IReadOnlyList<WeightHintRequest>? WeightHints,
    IReadOnlyList<Guid>? Forced,
    int? UserEstimateMinutes);

/// <summary>Body of <c>PUT /projects/{projectId}/forecasts/{forecastId}/link</c>: the key of the issue of the tracker, for example <c>DEMO-672</c> (the case does not matter). Its prefix must be the key of the project.</summary>
public sealed record LinkForecastRequest(string? IssueKey);
