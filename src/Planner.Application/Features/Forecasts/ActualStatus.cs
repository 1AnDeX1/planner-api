using Planner.Application.Abstractions.Persistence;

namespace Planner.Application.Features.Forecasts;

/// <summary>Where the "actual time" of a forecast stands. The fact is the logged time (worklog) of the linked issue, never its estimate.</summary>
public enum ActualStatus
{
    /// <summary>The forecast is not linked to an issue.</summary>
    NotLinked,

    /// <summary>Linked, but the issue is not imported yet, not completed yet, or the fact will be taken by the next import.</summary>
    Pending,

    /// <summary>The fact is there.</summary>
    Available,

    /// <summary>The issue is completed but gives no fact; <see cref="ActualUnavailableReason"/> says why.</summary>
    Unavailable,
}

public enum ActualUnavailableReason
{
    /// <summary>The issue has no logged time (it may have an estimate, which is never a fact).</summary>
    NoWorklog,

    /// <summary>The issue cannot be used: deleted in the tracker, an excluded resolution, an inconsistent snapshot, or too little time.</summary>
    NotUsable,
}

/// <summary>The one place that decides the <see cref="ActualStatus"/> of a forecast.</summary>
public static class ActualAvailability
{
    public static (ActualStatus Status, ActualUnavailableReason? Reason) Evaluate(bool linked, bool hasActual, IssueActualState? issue)
    {
        if (!linked)
        {
            return (ActualStatus.NotLinked, null);
        }

        if (hasActual)
        {
            return (ActualStatus.Available, null);
        }

        if (issue is null)
        {
            return (ActualStatus.Pending, null);
        }

        if (issue.DeletedInTracker)
        {
            return (ActualStatus.Unavailable, ActualUnavailableReason.NotUsable);
        }

        if (!issue.IsDone)
        {
            return (ActualStatus.Pending, null);
        }

        if (issue.TimeSpentMinutes is null or <= 0)
        {
            return (ActualStatus.Unavailable, ActualUnavailableReason.NoWorklog);
        }

        // A completed, usable issue with a worklog gives its fact at the next import.
        return issue.IsEligible
            ? (ActualStatus.Pending, null)
            : (ActualStatus.Unavailable, ActualUnavailableReason.NotUsable);
    }
}
