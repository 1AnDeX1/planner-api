using System.Diagnostics.CodeAnalysis;
using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>A working interval of a day, <c>[From, To)</c>.</summary>
public readonly record struct WorkInterval(TimeOnly From, TimeOnly To)
{
    public int Minutes => (int)(To - From).TotalMinutes;
}

/// <summary>
/// Working calendar of a project: time zone, working weekdays (ISO 1 = Monday ... 7 = Sunday), working intervals of a day
/// and holidays. Immutable; collections are kept sorted so that structural equality does not depend on input order.
/// </summary>
public sealed class WorkCalendar : ValueObject
{
    public const string DefaultTimeZoneId = "Europe/Kyiv";

    private static readonly DateOnly EarliestHoliday = new(1970, 1, 1);
    private static readonly DateOnly LatestHoliday = new(2100, 12, 31);

    private WorkCalendar(string timeZoneId, int[] workDays, WorkInterval[] workHours, DateOnly[] holidays)
    {
        TimeZoneId = timeZoneId;
        WorkDays = workDays;
        WorkHours = workHours;
        Holidays = holidays;
    }

    /// <summary>Europe/Kyiv, Monday to Friday, 09:00-18:00, no holidays.</summary>
    public static WorkCalendar Default { get; } = Create(
        DefaultTimeZoneId,
        [1, 2, 3, 4, 5],
        [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(18, 0))],
        []);

    /// <summary>IANA time zone id.</summary>
    public string TimeZoneId { get; }

    public IReadOnlyList<int> WorkDays { get; }

    public IReadOnlyList<WorkInterval> WorkHours { get; }

    public IReadOnlyList<DateOnly> Holidays { get; }

    /// <summary>Total length of the working intervals of one day, in minutes.</summary>
    public int WorkDayMinutes => WorkHours.Sum(interval => interval.Minutes);

    public static WorkCalendar Create(
        string? timeZoneId,
        IEnumerable<int>? workDays,
        IEnumerable<WorkInterval>? workHours,
        IEnumerable<DateOnly>? holidays)
        => TryCreate(timeZoneId, workDays, workHours, holidays, out var value, out var violations)
            ? value
            : throw new DomainException("Invalid work calendar: " + string.Join(", ", violations.Select(v => $"{v.Field}={v.Code}")));

    public static bool TryCreate(
        string? timeZoneId,
        IEnumerable<int>? workDays,
        IEnumerable<WorkInterval>? workHours,
        IEnumerable<DateOnly>? holidays,
        [NotNullWhen(true)] out WorkCalendar? value,
        out IReadOnlyList<Violation> violations)
    {
        var found = new List<Violation>();

        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            found.Add(new Violation("timeZone", "required"));
        }
        else if (!IsKnownTimeZone(timeZoneId))
        {
            found.Add(new Violation("timeZone", "invalid_time_zone"));
        }

        var days = (workDays ?? []).Distinct().Order().ToArray();
        if (days.Length == 0)
        {
            found.Add(new Violation("workDays", "required"));
        }
        else if (days.Any(day => day is < 1 or > 7))
        {
            found.Add(new Violation("workDays", "invalid_work_days"));
        }

        var hours = (workHours ?? []).Distinct().OrderBy(interval => interval.From).ThenBy(interval => interval.To).ToArray();
        if (hours.Length == 0)
        {
            found.Add(new Violation("workHours", "required"));
        }
        else if (hours.Any(interval => interval.From >= interval.To))
        {
            found.Add(new Violation("workHours", "invalid_work_hours"));
        }
        else if (HasOverlap(hours))
        {
            found.Add(new Violation("workHours", "overlap"));
        }

        var holidayDates = (holidays ?? []).Distinct().Order().ToArray();
        if (holidayDates.Any(date => date < EarliestHoliday || date > LatestHoliday))
        {
            found.Add(new Violation("holidays", "invalid_holiday"));
        }

        violations = found;
        value = found.Count == 0 ? new WorkCalendar(timeZoneId!.Trim(), days, hours, holidayDates) : null;
        return value is not null;
    }

    /// <summary>Resolves <see cref="TimeZoneId"/>; the id was verified when the calendar was created.</summary>
    public TimeZoneInfo ResolveTimeZone() => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return TimeZoneId;

        yield return WorkDays.Count;
        foreach (var day in WorkDays)
        {
            yield return day;
        }

        yield return WorkHours.Count;
        foreach (var interval in WorkHours)
        {
            yield return interval;
        }

        yield return Holidays.Count;
        foreach (var holiday in Holidays)
        {
            yield return holiday;
        }
    }

    private static bool IsKnownTimeZone(string timeZoneId)
    {
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
            return true;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }

    // Intervals are sorted by start: an interval overlaps when it starts before the previous one ends.
    private static bool HasOverlap(WorkInterval[] sorted)
    {
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i].From < sorted[i - 1].To)
            {
                return true;
            }
        }

        return false;
    }
}
