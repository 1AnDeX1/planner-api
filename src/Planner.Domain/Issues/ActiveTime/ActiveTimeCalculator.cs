using Planner.Domain.Projects;

namespace Planner.Domain.Issues.ActiveTime;

/// <summary>
/// Active time of an issue: working minutes spent in statuses whose role is <see cref="StatusRole.InWork"/>.
/// A pure function of the timeline, the status roles and the working calendar.
/// </summary>
public static class ActiveTimeCalculator
{
    /// <exception cref="ArgumentException">An interval refers to a status that is not in <paramref name="statuses"/> (a data error of the import).</exception>
    public static ActiveTimeResult Calculate(
        IReadOnlyList<IntervalDraft> intervals,
        IReadOnlyDictionary<Guid, StatusInfo> statuses,
        WorkCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        ArgumentNullException.ThrowIfNull(statuses);
        ArgumentNullException.ThrowIfNull(calendar);

        var infos = intervals.Select(interval => Resolve(interval, statuses)).ToArray();
        var zone = calendar.ResolveTimeZone();

        var total = TimeSpan.Zero;
        var perInterval = new int[intervals.Count];
        var episodes = 0;
        var insideEpisode = false;

        for (var i = 0; i < intervals.Count; i++)
        {
            // An open interval is still running: it neither adds minutes nor forms an episode.
            var counts = infos[i].Role == StatusRole.InWork && intervals[i].EndAt is not null;
            if (counts)
            {
                var worked = WorkingTime(intervals[i].StartAt, intervals[i].EndAt!.Value, calendar, zone);
                total += worked;
                perInterval[i] = Round(worked);
                if (!insideEpisode)
                {
                    episodes++;
                }
            }

            insideEpisode = counts;
        }

        return new ActiveTimeResult(Round(total), episodes, IsReopened(infos), perInterval);
    }

    private static StatusInfo Resolve(IntervalDraft interval, IReadOnlyDictionary<Guid, StatusInfo> statuses)
        => statuses.TryGetValue(interval.StatusId, out var info)
            ? info
            : throw new ArgumentException($"Status {interval.StatusId} of the timeline is not among the project statuses.", nameof(statuses));

    // A "done" interval followed (at any distance) by an interval of another category.
    private static bool IsReopened(StatusInfo[] infos)
    {
        var seenDone = false;
        foreach (var info in infos)
        {
            if (info.Category == TrackerCategory.Done)
            {
                seenDone = true;
            }
            else if (seenDone)
            {
                return true;
            }
        }

        return false;
    }

    private static int Round(TimeSpan time) => (int)Math.Round(time.TotalMinutes, MidpointRounding.AwayFromZero);

    /// <summary>Overlap of <c>[start, end)</c> with the working windows of every local date of the calendar's time zone.</summary>
    private static TimeSpan WorkingTime(DateTimeOffset start, DateTimeOffset end, WorkCalendar calendar, TimeZoneInfo zone)
    {
        var total = TimeSpan.Zero;
        if (end <= start)
        {
            return total;
        }

        var firstDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime);
        var lastDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, zone).DateTime);

        for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            if (!IsWorkingDay(day, calendar))
            {
                continue;
            }

            foreach (var window in calendar.WorkHours)
            {
                var from = ToInstant(day, window.From, zone);
                var to = ToInstant(day, window.To, zone);
                var overlapStart = start > from ? start : from;
                var overlapEnd = end < to ? end : to;
                if (overlapEnd > overlapStart)
                {
                    total += overlapEnd - overlapStart;
                }
            }
        }

        return total;
    }

    private static bool IsWorkingDay(DateOnly day, WorkCalendar calendar)
    {
        var isoDay = day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;
        return calendar.WorkDays.Contains(isoDay) && !calendar.Holidays.Contains(day);
    }

    /// <summary>
    /// The instant of a local time. A time that does not exist (the spring gap) moves forward by the length of the gap;
    /// a time that happens twice (the autumn repeat) is taken at its first occurrence.
    /// </summary>
    private static DateTimeOffset ToInstant(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(time);

        if (zone.IsInvalidTime(local))
        {
            // Local time minus the offset in force before the gap is the original time shifted forward by the gap.
            var before = local;
            do
            {
                before = before.AddHours(-1);
            }
            while (zone.IsInvalidTime(before));

            return new DateTimeOffset(local, zone.GetUtcOffset(before));
        }

        if (zone.IsAmbiguousTime(local))
        {
            return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max());
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
