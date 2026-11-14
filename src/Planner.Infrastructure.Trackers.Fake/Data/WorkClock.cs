namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// The working time of the generator: Europe/Kyiv, Monday to Friday, 09:00-18:00 (a window is half open). A deliberately small,
/// independent implementation: it shares no code with the domain's <c>ActiveTimeCalculator</c>, so that the "truth" test compares two
/// separate computations of the same thing.
/// </summary>
public sealed class WorkClock
{
    private static readonly TimeOnly DayStart = new(9, 0);
    private static readonly TimeOnly DayEnd = new(18, 0);

    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    /// <summary>The first working minute at or after <paramref name="instant"/>: the instant itself inside a window, else the next 09:00 of a working day.</summary>
    public DateTimeOffset NextWorkingMinute(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, _zone).DateTime;
        var date = DateOnly.FromDateTime(local);
        var time = TimeOnly.FromDateTime(local);

        if (IsWorkingDay(date))
        {
            if (time < DayStart)
            {
                return At(date, DayStart);
            }

            if (time < DayEnd)
            {
                return instant;
            }
        }

        return At(NextWorkingDate(date.AddDays(1)), DayStart);
    }

    /// <summary>
    /// The moment at which exactly <paramref name="minutes"/> working minutes have passed since <paramref name="start"/>. When the last
    /// minute ends a window the result is 18:00 of that day, not 09:00 of the next one. Zero minutes give <paramref name="start"/>.
    /// </summary>
    public DateTimeOffset AddWorkingMinutes(DateTimeOffset start, int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minutes);
        if (minutes == 0)
        {
            return start;
        }

        var cursor = NextWorkingMinute(start);
        var remaining = minutes;

        while (true)
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cursor, _zone).DateTime);
            var available = (int)(At(date, DayEnd) - cursor).TotalMinutes;
            if (remaining <= available)
            {
                return cursor.AddMinutes(remaining);
            }

            remaining -= available;
            cursor = At(NextWorkingDate(date.AddDays(1)), DayStart);
        }
    }

    private static bool IsWorkingDay(DateOnly date) => date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    private static DateOnly NextWorkingDate(DateOnly from)
    {
        var date = from;
        while (!IsWorkingDay(date))
        {
            date = date.AddDays(1);
        }

        return date;
    }

    // The windows are far from the clock changes (they happen at 03:00-04:00), so the offset of a local time is unambiguous.
    private DateTimeOffset At(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, _zone.GetUtcOffset(local));
    }
}
