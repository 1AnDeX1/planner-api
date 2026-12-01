namespace Planner.Domain.Projects;

/// <summary>
/// How often the schedule imports a project (plan 18). <see cref="Off"/> is the default: nothing is imported unless somebody asks.
/// Any other value also puts the project into the weekly full import.
/// </summary>
public enum AutoSyncMode
{
    Off,
    Hourly,
    Every6h,
    Daily,
}
