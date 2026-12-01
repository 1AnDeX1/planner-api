using System.Text.Json.Serialization;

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
    int? UserEstimateMinutes,
    bool? ConfidentInTask = null);

/// <summary>An analog to leave out. <c>reason</c>: <c>otherTechnology</c>, <c>anomaly</c>, <c>tooOld</c> or <c>other</c> (camelCase, like every value of the API).</summary>
public sealed record ExcludedAnalogRequest(Guid IssueId, string? Reason, string? Note);

/// <summary>
/// Body of <c>POST /projects/{projectId}/forecasts/{forecastId}/recalculate</c>: what changes in what you did to the analogs (excluded some,
/// added some of your own) and in your estimate. A member that is <b>left out</b> keeps what the forecast has stored; a member that is sent
/// replaces it, and an empty list (or null) clears it; <c>userEstimateMinutes: null</c> removes the estimate. <c>{}</c> recalculates with the
/// stored state.
/// </summary>
public sealed class RecalculateForecastRequest
{
    private readonly IReadOnlyList<ExcludedAnalogRequest>? _excluded;
    private readonly IReadOnlyList<Guid>? _forced;
    private readonly int? _userEstimateMinutes;

    // The serializer calls an initializer only for a member that is in the body, an explicit null included: that is how "left out" and
    // "sent as null" are told apart.
    public IReadOnlyList<ExcludedAnalogRequest>? Excluded
    {
        get => _excluded;
        init
        {
            _excluded = value;
            HasExcluded = true;
        }
    }

    public IReadOnlyList<Guid>? Forced
    {
        get => _forced;
        init
        {
            _forced = value;
            HasForced = true;
        }
    }

    public int? UserEstimateMinutes
    {
        get => _userEstimateMinutes;
        init
        {
            _userEstimateMinutes = value;
            HasUserEstimateMinutes = true;
        }
    }

    [JsonIgnore]
    public bool HasExcluded { get; private init; }

    [JsonIgnore]
    public bool HasForced { get; private init; }

    [JsonIgnore]
    public bool HasUserEstimateMinutes { get; private init; }
}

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
