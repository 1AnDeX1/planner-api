using System.Text.Json;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

// Wire shapes of the project (contract C6). The JSON of forecastParameters and complexityMapping is the same
// as in docs/DATABASE.md (4.3, 4.3.1, 4.3.2); these records are the API's own copy, so the domain types stay free of
// serializer details and the API stays stable if the domain changes.

public enum ReadinessLevel
{
    Red,
    Yellow,
    Green,
}

/// <summary>How many eligible issues of a project come from each source of the target time. Counts only.</summary>
public sealed record SourceCountsDto(int Worklog, int Estimate);

public sealed record ReadinessDto(ReadinessLevel Level, int EligibleCount, int NMin, SourceCountsDto TargetSources);

public record ForecastParametersDto(
    double AlphaText,
    double AlphaLabels,
    double AlphaArea,
    int NMin,
    double SMin,
    int WMax,
    double EpsBorder,
    int NCl,
    int AnalogsShown,
    double RiskMediumFrom,
    double RiskHighFrom,
    int TrustHighN,
    double TrustHighRatio,
    int TrustMediumN,
    double TrustMediumRatio,
    TextMode TextMode,
    long Seed,
    int KMinGroup)
{
    public static ForecastParametersDto From(ForecastParameters p) => new(
        p.AlphaText,
        p.AlphaLabels,
        p.AlphaArea,
        p.NMin,
        p.SMin,
        p.WMax,
        p.EpsBorder,
        p.NCl,
        p.AnalogsShown,
        p.RiskMediumFrom,
        p.RiskHighFrom,
        p.TrustHighN,
        p.TrustHighRatio,
        p.TrustMediumN,
        p.TrustMediumRatio,
        p.TextMode,
        p.Seed,
        p.KMinGroup);
}

/// <summary>
/// What can be done with the project. <c>SupportsIssueCreation</c>: the owner of the project's connection has allowed the creation of
/// issues and the tracker can do it (plan 15).
/// </summary>
public sealed record CapabilitiesDto(bool SupportsSprints, bool SupportsLinks, bool SupportsIssueCreation, bool SupportsBacklog = false)
{
    public static CapabilitiesDto None { get; } = new(false, false, false);
}

public sealed record ProjectDto(
    Guid Id,
    Guid ConnectionId,
    string Name,
    string ExternalKey,
    TrackerType TrackerType,
    int WorkDayMinutes,
    ReadinessDto Readiness,
    ForecastParametersDto ForecastParameters,
    CapabilitiesDto Capabilities);

/// <summary>What the read side returns for a project; <see cref="ProjectDtoFactory"/> adds readiness and capabilities.</summary>
public sealed record ProjectRow(
    Guid Id,
    Guid ConnectionId,
    string Name,
    string ExternalKey,
    TrackerType TrackerType,
    int WorkDayMinutes,
    ForecastParameters ForecastParameters,
    bool AllowIssueCreation)
{
    public static ProjectRow From(Project project, TrackerType trackerType, bool allowIssueCreation) => new(
        project.Id,
        project.ConnectionId,
        project.Name,
        project.ExternalKey,
        trackerType,
        project.WorkDayMinutes,
        project.ForecastParameters,
        allowIssueCreation);
}

