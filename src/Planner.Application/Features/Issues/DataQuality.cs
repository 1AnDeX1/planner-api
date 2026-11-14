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

/// <summary>A status the team lead has not confirmed (its role is still the system's guess) although issues passed through it.</summary>
public sealed record UnconfirmedStatusDto(Guid StatusId, string Name, TrackerCategory TrackerCategory, StatusRole Role, int IssueCount);

/// <summary>Eligible issues of one type or component; <see cref="LowData"/> when there are too few to rely on.</summary>
public sealed record EligibleGroupDto(string Value, int Count, bool LowData);

public sealed record LastSyncDto(SyncKind Kind, SyncStatus Status, DateTimeOffset? FinishedAt);

/// <summary>What the query returns: everything of the report but the readiness, which needs the settings of the project.</summary>
public sealed record DataQualityData(
    int CompletedCount,
    int EligibleCount,
    IReadOnlyList<IneligibleReasonCountDto> Ineligible,
    IReadOnlyList<SnapshotQualityCountDto> SnapshotQuality,
    CompletedRangeDto? CompletedRange,
    double ComplexityCoverage,
    IReadOnlyList<UnconfirmedStatusDto> UnconfirmedStatuses,
    IReadOnlyList<EligibleGroupDto> EligibleByType,
    IReadOnlyList<EligibleGroupDto> EligibleByComponent,
    LastSyncDto? LastSync,
    int StaleIssueCount,
    double RawHistoryCoverage)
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
    IReadOnlyList<UnconfirmedStatusDto> UnconfirmedStatuses,
    IReadOnlyList<EligibleGroupDto> EligibleByType,
    IReadOnlyList<EligibleGroupDto> EligibleByComponent,
    ReadinessDto Readiness,
    LastSyncDto? LastSync,
    int StaleIssueCount,
    double RawHistoryCoverage)
{
    public static DataQualityDto From(DataQualityData data, ReadinessDto readiness) => new(
        data.CompletedCount,
        data.EligibleCount,
        data.Ineligible,
        data.SnapshotQuality,
        data.CompletedRange,
        data.ComplexityCoverage,
        data.UnconfirmedStatuses,
        data.EligibleByType,
        data.EligibleByComponent,
        readiness,
        data.LastSync,
        data.StaleIssueCount,
        data.RawHistoryCoverage);
}

public sealed record GetDataQualityQuery(Guid ProjectId) : IQuery<DataQualityDto>;

/// <summary>The data quality report, for the team lead of the project.</summary>
public sealed class GetDataQualityHandler(
    IProjectAccess access,
    IProjectQueries projects,
    IDataQualityQueries queries,
    ProjectDtoFactory dtos) : IQueryHandler<GetDataQualityQuery, DataQualityDto>
{
    public async Task<Result<DataQualityDto>> HandleAsync(GetDataQualityQuery query, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await projects.GetDetailsAsync(query.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var data = await queries.GetAsync(query.ProjectId, ct);
        return DataQualityDto.From(data, dtos.CreateReadiness(data.EligibleCount, project.ForecastParameters.NMin));
    }
}
