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
public sealed class ProjectDtoFactory
{
    private readonly IProjectReadinessProvider _readiness;
    private readonly ITrackerAdapterFactory _adapters;
    private readonly IOptions<ReadinessOptions> _options;

    public ProjectDtoFactory(
        IProjectReadinessProvider readiness,
        ITrackerAdapterFactory adapters,
        IOptions<ReadinessOptions> options)
    {
        _readiness = readiness;
        _adapters = adapters;
        _options = options;
    }

    public async Task<ProjectDto> CreateAsync(ProjectRow row, CancellationToken ct)
    {
        var eligible = await _readiness.GetEligibleAsync(row.Id, ct);

        return new ProjectDto(
            row.Id,
            row.ConnectionId,
            row.Name,
            row.ExternalKey,
            row.TrackerType,
            row.WorkDayMinutes,
            CreateReadiness(eligible, row.ForecastParameters.NMin),
            ForecastParametersDto.From(row.ForecastParameters),
            CapabilitiesOf(row.TrackerType, row.AllowIssueCreation));
    }

    /// <summary>The readiness of a project that has these eligible issues (by source of the target time).</summary>
    public ReadinessDto CreateReadiness(EligibleBySource eligible, int nMin)
        => new(LevelFor(eligible.Total), eligible.Total, nMin, new SourceCountsDto(eligible.Worklog, eligible.Estimate));

    public Task<ProjectDto> CreateAsync(Project project, TrackerType trackerType, bool allowIssueCreation, CancellationToken ct)
        => CreateAsync(ProjectRow.From(project, trackerType, allowIssueCreation), ct);

    private ReadinessLevel LevelFor(int eligibleCount)
    {
        var settings = _options.Value;
        return eligibleCount >= settings.GreenFrom ? ReadinessLevel.Green
            : eligibleCount >= settings.YellowFrom ? ReadinessLevel.Yellow
            : ReadinessLevel.Red;
    }

    // No adapter (for example Jira before its adapter exists) means no optional features.
    private CapabilitiesDto CapabilitiesOf(TrackerType type, bool allowIssueCreation)
        => _adapters.Get(type)?.Capabilities is { } capabilities
            ? new CapabilitiesDto(capabilities.SupportsSprints, capabilities.SupportsLinks, allowIssueCreation && capabilities.CanCreateIssues, capabilities.SupportsBacklog)
            : CapabilitiesDto.None;
}
