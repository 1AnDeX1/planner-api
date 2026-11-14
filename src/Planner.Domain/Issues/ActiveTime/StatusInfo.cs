using Planner.Domain.Projects;

namespace Planner.Domain.Issues.ActiveTime;

/// <summary>What the calculation needs to know about a project status.</summary>
public sealed record StatusInfo(Guid Id, StatusRole Role, TrackerCategory Category);
