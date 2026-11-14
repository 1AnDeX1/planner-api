namespace Planner.Domain.Projects;

/// <summary>How time spent in a tracker status counts towards active time.</summary>
public enum StatusRole
{
    InWork,
    Waiting,
    NotCounted,
}
