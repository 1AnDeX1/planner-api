namespace Planner.WebApi.Contracts.Projects;

/// <summary>Body of <c>POST /projects</c>: which project of which of the caller's connections to link.</summary>
public sealed record CreateProjectRequest(Guid? ConnectionId, string? ExternalProjectId);
