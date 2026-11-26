namespace Planner.WebApi.Contracts.Forecasts;

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts</c>: the new issue. <c>title</c> and <c>issueType</c> are required: the type is a hard filter
/// (the new issue is only compared with completed issues of exactly that type). Components (or the Area Path) and labels are compared
/// case-insensitively and without surrounding spaces; <c>userEstimateMinutes</c> is your own estimate.
/// </summary>
public sealed record CreateForecastRequest(
    string? Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string>? Components,
    IReadOnlyList<string>? Labels,
    int? UserEstimateMinutes);

/// <summary>An analog to leave out. <c>reason</c>: <c>otherTechnology</c>, <c>anomaly</c>, <c>tooOld</c> or <c>other</c> (camelCase, like every value of the API).</summary>
public sealed record ExcludedAnalogRequest(Guid IssueId, string? Reason, string? Note);

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts/{forecastId}/recalculate</c>: the <b>complete</b> state of what you did to the analogs
/// (excluded some, added some of your own).
/// Whatever is missing is empty: an empty body cancels all earlier actions. <c>userEstimateMinutes</c> missing means "no estimate".
/// </summary>
public sealed record RecalculateForecastRequest(
    IReadOnlyList<ExcludedAnalogRequest>? Excluded,
    IReadOnlyList<Guid>? Forced,
    int? UserEstimateMinutes);

/// <summary>Body of <c>PUT /projects/{projectId}/forecasts/{forecastId}/link</c>: the key of the issue of the tracker, for example <c>DEMO-672</c> (the case does not matter). Its prefix must be the key of the project.</summary>
public sealed record LinkForecastRequest(string? IssueKey);

/// <summary>
/// Body of <c>POST /projects/{id}/forecasts/{forecastId}/tracker-issue</c>; every member is optional. A missing <c>summary</c>,
/// <c>description</c> or <c>issueTypeName</c> is taken from the forecast (an empty <c>description</c> means none). <c>ToString()</c> hides
/// the texts.
/// </summary>
public sealed record CreateTrackerIssueRequest(
    string? Summary = null,
    string? Description = null,
    string? IssueTypeName = null,
    bool IncludeEstimate = false,
    bool IncludeForecastRange = false)
{
    public override string ToString()
        => $"{nameof(CreateTrackerIssueRequest)} {{ IncludeEstimate = {IncludeEstimate}, IncludeForecastRange = {IncludeForecastRange} }}";
}
