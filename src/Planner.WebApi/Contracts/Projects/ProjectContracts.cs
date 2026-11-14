using Planner.Domain.Projects;

namespace Planner.WebApi.Contracts.Projects;

/// <summary>Body of <c>POST /projects</c>: which project of which of the caller's connections to link.</summary>
public sealed record CreateProjectRequest(Guid? ConnectionId, string? ExternalProjectId);

public sealed record StatusRoleRequest(Guid? StatusId, StatusRole? Role);

/// <summary>Body of <c>PUT /projects/{id}/status-mapping</c>: a partial list is fine; the statuses named become confirmed.</summary>
public sealed record UpdateStatusMappingRequest(IReadOnlyList<StatusRoleRequest>? Statuses);

public sealed record WorkHoursRequest(string? From, string? To);

/// <summary>Body of <c>PUT /projects/{id}/calendar</c>. Times are <c>HH:mm</c>, holidays <c>yyyy-MM-dd</c>, work days ISO numbers (1 = Monday).</summary>
public sealed record UpdateCalendarRequest(
    string? TimeZone,
    IReadOnlyList<int>? WorkDays,
    IReadOnlyList<WorkHoursRequest>? WorkHours,
    IReadOnlyList<string>? Holidays);
