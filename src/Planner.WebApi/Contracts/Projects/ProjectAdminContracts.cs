namespace Planner.WebApi.Contracts.Projects;

/// <summary>Body of <c>POST /projects/{projectId}/members</c>. <c>role</c> is <c>developer</c> or <c>teamLead</c>; the address is matched without regard to case.</summary>
public sealed record AddMemberRequest(string? Email, string? Role);

/// <summary>Body of <c>PUT /projects/{projectId}/members/{userId}</c>. <c>role</c> is <c>developer</c> or <c>teamLead</c>.</summary>
public sealed record ChangeMemberRoleRequest(string? Role);

/// <summary>Body of <c>DELETE /projects/{projectId}</c>: the tracker key of the project, typed to confirm (any case).</summary>
public sealed record DeleteProjectRequest(string? ConfirmKey);
