namespace Planner.Domain.Issues;

/// <summary>A change of the assignee; <c>PersonId</c> is <c>null</c> when the issue became unassigned.</summary>
public sealed record AssigneeChange(DateTimeOffset At, Guid? PersonId);

/// <summary>
/// The person behind a completed issue: its assignee at completion. Used only for the owner's profile of accuracy and for the anonymous
/// team analytics, never returned with analogs. The logged time of everybody on the issue is attributed to this person (ADR 0014).
/// </summary>
public static class PrimaryPersonResolver
{
    /// <param name="initialPersonId">The assignee at creation.</param>
    /// <param name="changes">The assignee changes of the issue, in any order.</param>
    /// <param name="completedAt">When the issue was completed; changes after it are ignored.</param>
    /// <param name="botPersonIds">People that are automation: never chosen.</param>
    public static Guid? Resolve(Guid? initialPersonId, IReadOnlyList<AssigneeChange> changes, DateTimeOffset completedAt, ISet<Guid> botPersonIds)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(botPersonIds);

        var holder = initialPersonId;
        foreach (var change in changes.Where(change => change.At <= completedAt).OrderBy(change => change.At))
        {
            holder = change.PersonId;
        }

        return holder is { } person && !botPersonIds.Contains(person) ? person : null;
    }
}
