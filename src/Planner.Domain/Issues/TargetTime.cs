namespace Planner.Domain.Issues;

/// <summary>
/// Where the target time of an issue comes from. The database spelling is the snake_case name (<c>worklog</c>, <c>estimate</c>).
/// The order in which the sources are tried is kept in one place only: <see cref="TargetTimeResolver"/>.
/// </summary>
public enum TargetSource
{
    /// <summary>The time people logged on the issue (issue-level <c>timespent</c>): the effort, not the duration.</summary>
    Worklog,

    /// <summary>The original estimate of the issue (<c>timeoriginalestimate</c>).</summary>
    Estimate,
}

/// <summary>The target time of an issue in whole minutes (always above zero) and where it came from.</summary>
public sealed record TargetTime(int Minutes, TargetSource Source);

/// <summary>
/// The one place that knows the chain of sources of the target time (ADR 0014): the logged time when it is above zero, otherwise the
/// original estimate when it is above zero, otherwise there is no target and the issue cannot serve as an analog. Story points are never
/// converted to time. The inputs are already whole minutes (the adapter converts seconds, half away from zero), so a few seconds of
/// logged time are zero minutes and fall through to the estimate.
/// </summary>
public static class TargetTimeResolver
{
    public static TargetTime? Resolve(int? timeSpentMinutes, int? originalEstimateMinutes)
    {
        if (timeSpentMinutes is > 0)
        {
            return new TargetTime(timeSpentMinutes.Value, TargetSource.Worklog);
        }

        if (originalEstimateMinutes is > 0)
        {
            return new TargetTime(originalEstimateMinutes.Value, TargetSource.Estimate);
        }

        return null;
    }
}
