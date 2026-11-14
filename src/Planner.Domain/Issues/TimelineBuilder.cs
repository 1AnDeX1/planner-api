namespace Planner.Domain.Issues;

/// <summary>Builds the intervals an issue spent in statuses (by assignee) from its creation state and its changes.</summary>
public static class TimelineBuilder
{
    /// <summary>
    /// The intervals are consecutive (<c>EndAt[i] == StartAt[i + 1]</c>, <c>EndAt &gt; StartAt</c>), the last one is open.
    /// Changes before the creation are moved to it; of several changes at the same moment the last one acts;
    /// a change that leaves the state as it is (same status, same assignee) is ignored.
    /// </summary>
    public static IReadOnlyList<IntervalDraft> Build(
        DateTimeOffset createdAt,
        Guid initialStatusId,
        Guid? initialPersonId,
        IReadOnlyList<StatusTransition> transitions,
        IReadOnlyList<AssigneeChange> assigneeChanges)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        ArgumentNullException.ThrowIfNull(assigneeChanges);

        var statusAt = LastPerMoment(createdAt, transitions.Select(t => (t.At, t.ToStatusId)));
        var personAt = LastPerMoment(createdAt, assigneeChanges.Select(c => (c.At, c.PersonId)));

        var moments = statusAt.Keys.Union(personAt.Keys).Order();

        var intervals = new List<IntervalDraft>();
        var status = initialStatusId;
        var person = initialPersonId;
        var start = createdAt;

        foreach (var moment in moments)
        {
            var nextStatus = statusAt.TryGetValue(moment, out var toStatus) ? toStatus : status;
            var nextPerson = personAt.TryGetValue(moment, out var toPerson) ? toPerson : person;
            if (nextStatus == status && nextPerson == person)
            {
                continue;
            }

            // A change at the very moment of creation replaces the initial state instead of leaving an empty interval.
            if (moment > start)
            {
                intervals.Add(new IntervalDraft(status, start, moment, person));
                start = moment;
            }

            status = nextStatus;
            person = nextPerson;
        }

        intervals.Add(new IntervalDraft(status, start, null, person));
        return intervals;
    }

    // Input sorted stably by time and raised to the creation; the later of two events at one moment overwrites the earlier.
    private static SortedDictionary<DateTimeOffset, T> LastPerMoment<T>(DateTimeOffset createdAt, IEnumerable<(DateTimeOffset At, T Value)> events)
    {
        var result = new SortedDictionary<DateTimeOffset, T>();
        foreach (var (at, value) in events.OrderBy(e => e.At))
        {
            result[at < createdAt ? createdAt : at] = value;
        }

        return result;
    }
}
