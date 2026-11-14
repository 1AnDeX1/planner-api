using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

/// <summary>Configuration section <c>Readiness</c>: how many eligible issues make a project yellow and green.</summary>
public sealed class ReadinessOptions
{
    public const string SectionName = "Readiness";

    public int YellowFrom { get; set; } = 50;

    public int GreenFrom { get; set; } = 200;
}

/// <summary>Completes a <see cref="ProjectRow"/>: the readiness level (from eligible issues) and the capabilities of its tracker.</summary>
public sealed class ProjectDtoFactory(
    IProjectReadinessProvider readiness,
    ITrackerAdapterFactory adapters,
    IOptions<ReadinessOptions> options)
{
    public async Task<ProjectDto> CreateAsync(ProjectRow row, CancellationToken ct)
    {
        var eligible = await readiness.GetEligibleCountAsync(row.Id, ct);

        return new ProjectDto(
            row.Id,
            row.ConnectionId,
            row.Name,
            row.ExternalKey,
            row.TrackerType,
            row.WorkCalendar.WorkDayMinutes,
            WorkCalendarDto.From(row.WorkCalendar),
            row.MappingVersion,
            new ReadinessDto(LevelFor(eligible), eligible, row.ForecastParameters.NMin),
            ForecastParametersDto.From(row.ForecastParameters),
            ComplexityMappingDto.From(row.ComplexityMapping),
            CapabilitiesOf(row.TrackerType));
    }

    /// <summary>The readiness of a project that has <paramref name="eligibleCount"/> eligible issues.</summary>
    public ReadinessDto CreateReadiness(int eligibleCount, int nMin) => new(LevelFor(eligibleCount), eligibleCount, nMin);

    public Task<ProjectDto> CreateAsync(Project project, TrackerType trackerType, CancellationToken ct)
        => CreateAsync(ProjectRow.From(project, trackerType), ct);

    private ReadinessLevel LevelFor(int eligibleCount)
    {
        var settings = options.Value;
        return eligibleCount >= settings.GreenFrom ? ReadinessLevel.Green
            : eligibleCount >= settings.YellowFrom ? ReadinessLevel.Yellow
            : ReadinessLevel.Red;
    }

    // No adapter (for example Jira before its adapter exists) means no optional features.
    private CapabilitiesDto CapabilitiesOf(TrackerType type)
        => adapters.Get(type)?.Capabilities is { } capabilities
            ? new CapabilitiesDto(capabilities.SupportsSprints, capabilities.SupportsLinks)
            : CapabilitiesDto.None;
}
