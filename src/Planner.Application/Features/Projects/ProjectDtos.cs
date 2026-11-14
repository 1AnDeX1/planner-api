using System.Globalization;
using System.Text.Json;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

// Wire shapes of the project (contract C6). The JSON of forecastParameters, complexityMapping and workCalendar is the same
// as in docs/DATABASE.md (4.3, 4.3.1, 4.3.2); these records are the API's own copy, so the domain types stay free of
// serializer details and the API stays stable if the domain changes.

public enum ReadinessLevel
{
    Red,
    Yellow,
    Green,
}

public sealed record ReadinessDto(ReadinessLevel Level, int EligibleCount, int NMin);

public sealed record WorkHoursDto(string From, string To);

public sealed record WorkCalendarDto(
    string TimeZone,
    IReadOnlyList<int> WorkDays,
    IReadOnlyList<WorkHoursDto> WorkHours,
    IReadOnlyList<string> Holidays)
{
    public const string TimeFormat = "HH:mm";
    public const string DateFormat = "yyyy-MM-dd";

    public static WorkCalendarDto From(WorkCalendar calendar) => new(
        calendar.TimeZoneId,
        [.. calendar.WorkDays],
        [.. calendar.WorkHours.Select(hours => new WorkHoursDto(
            hours.From.ToString(TimeFormat, CultureInfo.InvariantCulture),
            hours.To.ToString(TimeFormat, CultureInfo.InvariantCulture)))],
        [.. calendar.Holidays.Select(date => date.ToString(DateFormat, CultureInfo.InvariantCulture))]);
}

public sealed record OmegaDto(double Type, double Labels, double Components, double Complexity, double Text);

public record ForecastParametersDto(
    int? TauDays,
    double Kappa,
    int K,
    OmegaDto Omega,
    double KernelMinBandwidth,
    int NEffMin,
    int NMin,
    int WMax,
    double NominalCoverage,
    int CalibrationWindow,
    int CalibrationMin,
    double TrustHighFrom,
    double TrustMediumFrom,
    double RiskMediumFrom,
    double RiskHighFrom,
    double RhoDefault,
    int RhoMinGroups,
    int RhoWindow,
    int McRuns,
    double Lambda,
    int KMinGroup,
    int MinTypeCount,
    double Ridge)
{
    public static ForecastParametersDto From(ForecastParameters p) => new(
        p.TauDays,
        p.Kappa,
        p.K,
        new OmegaDto(p.Omega.Type, p.Omega.Labels, p.Omega.Components, p.Omega.Complexity, p.Omega.Text),
        p.KernelMinBandwidth,
        p.NEffMin,
        p.NMin,
        p.WMax,
        p.NominalCoverage,
        p.CalibrationWindow,
        p.CalibrationMin,
        p.TrustHighFrom,
        p.TrustMediumFrom,
        p.RiskMediumFrom,
        p.RiskHighFrom,
        p.RhoDefault,
        p.RhoMinGroups,
        p.RhoWindow,
        p.McRuns,
        p.Lambda,
        p.KMinGroup,
        p.MinTypeCount,
        p.Ridge);
}

public sealed record ComplexityRuleDto(decimal From, decimal To, int Level);

public record ComplexityMappingDto(ComplexitySource Source, DateTimeOffset? BuiltAt, IReadOnlyList<ComplexityRuleDto> Rules)
{
    public static ComplexityMappingDto From(ComplexityMapping mapping) => new(
        mapping.Source,
        mapping.BuiltAt,
        [.. mapping.Rules.Select(rule => new ComplexityRuleDto(rule.From, rule.To, rule.Level))]);
}

public sealed record CapabilitiesDto(bool SupportsSprints, bool SupportsLinks)
{
    public static CapabilitiesDto None { get; } = new(false, false);
}

public sealed record ProjectDto(
    Guid Id,
    Guid ConnectionId,
    string Name,
    string ExternalKey,
    TrackerType TrackerType,
    int WorkDayMinutes,
    WorkCalendarDto WorkCalendar,
    int MappingVersion,
    ReadinessDto Readiness,
    ForecastParametersDto ForecastParameters,
    ComplexityMappingDto ComplexityMapping,
    CapabilitiesDto Capabilities);

/// <summary>What the read side returns for a project; <see cref="ProjectDtoFactory"/> adds readiness and capabilities.</summary>
public sealed record ProjectRow(
    Guid Id,
    Guid ConnectionId,
    string Name,
    string ExternalKey,
    TrackerType TrackerType,
    WorkCalendar WorkCalendar,
    int MappingVersion,
    ForecastParameters ForecastParameters,
    ComplexityMapping ComplexityMapping)
{
    public static ProjectRow From(Project project, TrackerType trackerType) => new(
        project.Id,
        project.ConnectionId,
        project.Name,
        project.ExternalKey,
        trackerType,
        project.WorkCalendar,
        project.MappingVersion,
        project.ForecastParameters,
        project.ComplexityMapping);
}

/// <summary>A status of the project with the role stored and the role the system would suggest by itself.</summary>
public sealed record ProjectStatusDto(
    Guid Id,
    string ExternalStatusId,
    string Name,
    TrackerCategory TrackerCategory,
    StatusRole Role,
    RoleSource RoleSource,
    StatusRole SuggestedRole,
    bool InWorkflow,
    int? Position)
{
    public static ProjectStatusDto Create(
        Guid id,
        string externalStatusId,
        string name,
        TrackerCategory category,
        StatusRole role,
        RoleSource roleSource,
        bool inWorkflow,
        int? position)
        => new(id, externalStatusId, name, category, role, roleSource, StatusRoleSuggester.Suggest(category, name), inWorkflow, position);

    public static ProjectStatusDto From(ProjectStatus status)
        => Create(status.Id, status.ExternalStatusId, status.Name, status.TrackerCategory, status.Role, status.RoleSource, status.InWorkflow, status.Position);

    /// <summary>Workflow order; statuses without a position come last.</summary>
    public static IReadOnlyList<ProjectStatusDto> FromAll(IEnumerable<ProjectStatus> statuses)
        => [.. statuses
            .OrderBy(status => status.Position is null)
            .ThenBy(status => status.Position)
            .ThenBy(status => status.Name, StringComparer.Ordinal)
            .Select(From)];

    /// <summary>The role as it appears in the API and in audit details (camelCase).</summary>
    public static string RoleName(StatusRole role) => JsonNamingPolicy.CamelCase.ConvertName(role.ToString());
}
