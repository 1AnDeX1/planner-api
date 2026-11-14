using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>
/// The person who held the issue in work the longest. Used for the owner's accuracy profile and for depersonalized analytics only;
/// never returned with analogs.
/// </summary>
public static class PrimaryPersonSelector
{
    /// <summary>
    /// The person with the most working minutes in <see cref="StatusRole.InWork"/> intervals. Bots and unassigned intervals are left out;
    /// a tie goes to the person whose first in-work interval began earlier. <c>null</c> when nobody worked on the issue.
    /// </summary>
    public static Guid? Select(
        IReadOnlyList<IntervalDraft> intervals,
        ActiveTimeResult activeTime,
        IReadOnlyDictionary<Guid, StatusInfo> statuses,
        ISet<Guid> botPersonIds)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        ArgumentNullException.ThrowIfNull(activeTime);
        ArgumentNullException.ThrowIfNull(statuses);
        ArgumentNullException.ThrowIfNull(botPersonIds);

        if (activeTime.MinutesPerInterval.Count != intervals.Count)
        {
            throw new ArgumentException("The minutes per interval do not match the intervals.", nameof(activeTime));
        }

        var minutes = new Dictionary<Guid, int>();
        var firstStart = new Dictionary<Guid, DateTimeOffset>();

        for (var i = 0; i < intervals.Count; i++)
        {
            var interval = intervals[i];
            if (interval.PersonId is not { } person
                || botPersonIds.Contains(person)
                || !statuses.TryGetValue(interval.StatusId, out var status)
                || status.Role != StatusRole.InWork)
            {
                continue;
            }

            minutes[person] = minutes.GetValueOrDefault(person) + activeTime.MinutesPerInterval[i];
            if (!firstStart.TryGetValue(person, out var known) || interval.StartAt < known)
            {
                firstStart[person] = interval.StartAt;
            }
        }

        // Somebody who held the issue "in work" only outside working hours did not work on it.
        return minutes
            .Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => firstStart[pair.Key])
            .Select(pair => (Guid?)pair.Key)
            .FirstOrDefault();
    }
}
