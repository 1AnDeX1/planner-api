using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;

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
    int? UserEstimateMinutes);

public sealed record ForecastRiskDto(double ExceedProbability, RiskLevel Level);

public sealed record ForecastModelDto(string Engine, string Version);

/// <summary>The cluster of similar tasks the new task was placed in; null for a refusal and for a forecast of the earlier engine.</summary>
public sealed record ForecastClusterDto(int Size, double Similarity, bool Merged);

/// <summary>
/// How the text was compared: what the project asked for and what was used (they differ when <c>claude</c> was asked for and could
/// not be used; <c>FallbackReason</c> says why). Null for a forecast of the earlier engine.
/// </summary>
public sealed record ForecastTextModeDto(TextMode Requested, TextMode Used, TextFallbackReason? FallbackReason);

/// <summary>The cosines of the three blocks between the new task and an analog.</summary>
public sealed record WhySimilarDto(double Text, double Labels, double Area);

/// <summary>An analog; never says who worked on it.</summary>
public sealed record AnalogDto(
    Guid IssueId,
    string Key,
    string Title,
    string Url,
    string? IssueType,
    int Rank,
    double Similarity,
    int TargetMinutes,
    TargetSource TargetSource,
    int? OriginalEstimateMinutes,
    DateTimeOffset CompletedAt,
    bool Excluded,
    Planner.Domain.Predictions.ExclusionReason? ExclusionReason,
    string? ExclusionNote,
    bool AddedManually,
    WhySimilarDto? WhySimilar);

public sealed record NearestIssueDto(
    Guid IssueId,
    string Key,
    string Title,
    string Url,
    int Rank,
    double Similarity,
    int TargetMinutes,
    TargetSource TargetSource,
    DateTimeOffset CompletedAt);

/// <summary>
/// Why there is no forecast, and what there is instead. <c>AnalogCount</c> is how many analogs the cluster had (after the user's exclusions);
/// <c>RequiredIssueCount</c> is the <c>nMin</c> of the forecast's own parameters.
/// </summary>
public sealed record ForecastAbstainDto(
    AbstainReason Reason,
    int AnalogCount,
    int RequiredIssueCount,
    AnalogSourcesDto NearestSources,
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
/// What the linked issue really took, from its logged time only ("plan / fact"; the source is always the worklog). <c>WithinRange</c> is null for a refusal; <c>ActualToP50</c> too;
/// <c>ActualToUserEstimate</c> is null when the forecast has no estimate of the user.
/// </summary>
public sealed record ForecastActualDto(
    int EffortMinutes,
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
    ForecastRiskDto? Risk,
    int AnalogCount,
    ForecastClusterDto? Cluster,
    ForecastTextModeDto? TextMode,
    ForecastModelDto Model,
    DateTimeOffset AsOf,
    double NominalCoverage,
    IReadOnlyList<AnalogDto> Analogs,
    ForecastAbstainDto? Abstain,
    ForecastPreviousDto? Previous,
    string? LinkedExternalKey,
    Planner.Domain.Predictions.LinkSource LinkedSource,
    LinkedIssueDto? LinkedIssue,
    ForecastActualDto? Actual,
    ActualStatus ActualStatus,
    ActualUnavailableReason? ActualUnavailableReason,
    AnalogSourcesDto AnalogSources,
    bool ConfidentInTask,
    UserActionsDto UserActions);

/// <summary>One analog the author left out, as it is stored.</summary>
public sealed record UserExclusionDto(Guid IssueId, Planner.Domain.Predictions.ExclusionReason? Reason, string? Note);

/// <summary>
/// What the author did to the analogs: the whole stored state, whatever the result is (a refusal included). A client restores its state from
/// this and not from <c>analogs[]</c>, which holds only the shown issues. "My estimate" is <c>input.userEstimateMinutes</c>.
/// </summary>
public sealed record UserActionsDto(IReadOnlyList<UserExclusionDto> Excluded, IReadOnlyList<Guid> Forced);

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
    int? ActualEffortMinutes,
    ActualStatus ActualStatus,
    ActualUnavailableReason? ActualUnavailableReason,
    bool? WithinRange);

/// <summary>How many of the analogs behind a number come from each source of the target time. Counts only.</summary>
public sealed record AnalogSourcesDto(int Worklog, int Estimate)
{
    public static AnalogSourcesDto Of(IEnumerable<TargetSource> sources)
    {
        var list = sources.ToArray();
        return new AnalogSourcesDto(list.Count(source => source == TargetSource.Worklog), list.Count(source => source == TargetSource.Estimate));
    }
}
