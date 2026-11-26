using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Issues;

public sealed record IneligibleReasonCountDto(IneligibleReason Reason, int Count);

public sealed record SnapshotQualityCountDto(SnapshotQuality Quality, int Count);

public sealed record CompletedRangeDto(DateTimeOffset From, DateTimeOffset To);

/// <summary>Which source the target time of the completed issues comes from; <c>None</c> is a completed issue with neither logged time nor an estimate.</summary>
public enum TargetSourceKind
{
    Worklog,
    Estimate,
    None,
}

/// <summary>Completed issues by source of the target time (counts, and the share of all completed issues) and how many of them are eligible.</summary>
public sealed record TargetSourceCountDto(TargetSourceKind Source, int CompletedCount, double CompletedShare, int EligibleCount);

/// <summary>Eligible issues by where the story points of their snapshot come from.</summary>
public sealed record StoryPointsOriginCountDto(StoryPointsOrigin Origin, int EligibleCount);

/// <summary>Issues the tracker reports as done but that have no usable completion date; <c>BeforeCreatedCount</c> of them were given a date earlier than their creation.</summary>
public sealed record NoCompletedAtDto(int Count, int BeforeCreatedCount);

/// <summary>Eligible issues of one type or component; <see cref="LowData"/> when there are too few to rely on.</summary>
public sealed record EligibleGroupDto(string Value, int Count, bool LowData);

public sealed record LastSyncDto(SyncKind Kind, SyncStatus Status, DateTimeOffset? FinishedAt);

/// <summary>What the query returns: everything of the report but the readiness, which needs the settings of the project.</summary>
public sealed record DataQualityData(
    int CompletedCount,
    int EligibleCount,
    EligibleBySource EligibleBySource,
    IReadOnlyList<IneligibleReasonCountDto> Ineligible,
    IReadOnlyList<SnapshotQualityCountDto> SnapshotQuality,
    CompletedRangeDto? CompletedRange,
    double ComplexityCoverage,
    IReadOnlyList<TargetSourceCountDto> TargetSources,
    IReadOnlyList<StoryPointsOriginCountDto> StoryPointsOrigins,
    NoCompletedAtDto NoCompletedAt,
    IReadOnlyList<EligibleGroupDto> EligibleByType,
    IReadOnlyList<EligibleGroupDto> EligibleByComponent,
    LastSyncDto? LastSync,
    int StaleIssueCount)
{
    /// <summary>A group with fewer eligible issues than this is flagged <c>lowData</c>.</summary>
    public const int LowDataBelow = 5;
}

/// <summary>The data quality report of a project (docs/DATABASE.md, section 6, query 4).</summary>
public sealed record DataQualityDto(
    int CompletedCount,
    int EligibleCount,
    IReadOnlyList<IneligibleReasonCountDto> Ineligible,
    IReadOnlyList<SnapshotQualityCountDto> SnapshotQuality,
    CompletedRangeDto? CompletedRange,
    double ComplexityCoverage,
    IReadOnlyList<TargetSourceCountDto> TargetSources,
    IReadOnlyList<StoryPointsOriginCountDto> StoryPointsOrigins,
    NoCompletedAtDto NoCompletedAt,
    IReadOnlyList<EligibleGroupDto> EligibleByType,
    IReadOnlyList<EligibleGroupDto> EligibleByComponent,
    ReadinessDto Readiness,
    LastSyncDto? LastSync,
    int StaleIssueCount)
{
    public static DataQualityDto From(DataQualityData data, ReadinessDto readiness) => new(
        data.CompletedCount,
        data.EligibleCount,
        data.Ineligible,
        data.SnapshotQuality,
        data.CompletedRange,
        data.ComplexityCoverage,
        data.TargetSources,
        data.StoryPointsOrigins,
        data.NoCompletedAt,
        data.EligibleByType,
        data.EligibleByComponent,
        readiness,
        data.LastSync,
        data.StaleIssueCount);
}

public sealed record GetDataQualityQuery(Guid ProjectId) : IQuery<DataQualityDto>;

/// <summary>The data quality report, for the team lead of the project.</summary>
public sealed class GetDataQualityHandler : IQueryHandler<GetDataQualityQuery, DataQualityDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IDataQualityQueries _queries;
    private readonly ProjectDtoFactory _dtos;

    public GetDataQualityHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IDataQualityQueries queries,
        ProjectDtoFactory dtos)
    {
        _access = access;
        _projects = projects;
        _queries = queries;
        _dtos = dtos;
    }

    public async Task<Result<DataQualityDto>> HandleAsync(GetDataQualityQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await _projects.GetDetailsAsync(query.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var data = await _queries.GetAsync(query.ProjectId, ct);
        return DataQualityDto.From(data, _dtos.CreateReadiness(data.EligibleBySource, project.ForecastParameters.NMin));
    }
}
