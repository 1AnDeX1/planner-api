using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

public class WorkCalendarTests
{
    private static readonly WorkInterval Day = new(new TimeOnly(9, 0), new TimeOnly(18, 0));

    private static (bool Ok, IReadOnlyList<Violation> Violations) Try(
        string? zone = "Europe/Kyiv",
        int[]? days = null,
        WorkInterval[]? hours = null,
        DateOnly[]? holidays = null)
    {
        var ok = WorkCalendar.TryCreate(zone, days ?? [1, 2, 3, 4, 5], hours ?? [Day], holidays ?? [], out _, out var violations);
        return (ok, violations);
    }

    [Fact]
    public void Default_IsKyivMondayToFridayNineToEighteen()
    {
        var calendar = WorkCalendar.Default;

        calendar.TimeZoneId.ShouldBe("Europe/Kyiv");
        calendar.WorkDays.ShouldBe([1, 2, 3, 4, 5]);
        calendar.WorkHours.ShouldBe([Day]);
        calendar.Holidays.ShouldBeEmpty();
        calendar.WorkDayMinutes.ShouldBe(540);
    }

    [Fact]
    public void Default_ResolvesItsTimeZone()
        => WorkCalendar.Default.ResolveTimeZone().Id.ShouldNotBeNullOrEmpty();

    [Fact]
    public void WorkDayMinutes_SumsAllIntervals()
    {
        var calendar = WorkCalendar.Create(
            "Europe/Kyiv",
            [1],
            [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(13, 0)), new WorkInterval(new TimeOnly(14, 0), new TimeOnly(18, 30))],
            []);

        calendar.WorkDayMinutes.ShouldBe(240 + 270);
    }

    [Fact]
    public void TryCreate_NoWorkDays_Required()
        => Try(days: []).Violations.ShouldContain(new Violation("workDays", "required"));

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void TryCreate_DayOutsideIsoRange_InvalidWorkDays(int day)
        => Try(days: [1, day]).Violations.ShouldContain(new Violation("workDays", "invalid_work_days"));

    [Fact]
    public void TryCreate_NoWorkHours_Required()
        => Try(hours: []).Violations.ShouldContain(new Violation("workHours", "required"));

    [Fact]
    public void TryCreate_FromNotBeforeTo_InvalidWorkHours()
    {
        Try(hours: [new WorkInterval(new TimeOnly(18, 0), new TimeOnly(9, 0))]).Violations
            .ShouldContain(new Violation("workHours", "invalid_work_hours"));
        Try(hours: [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(9, 0))]).Violations
            .ShouldContain(new Violation("workHours", "invalid_work_hours"));
    }

    [Fact]
    public void TryCreate_OverlappingIntervals_Overlap()
        => Try(hours: [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(13, 0)), new WorkInterval(new TimeOnly(12, 0), new TimeOnly(18, 0))])
            .Violations.ShouldContain(new Violation("workHours", "overlap"));

    [Fact]
    public void TryCreate_TouchingIntervals_AreAllowed()
        => Try(hours: [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(13, 0)), new WorkInterval(new TimeOnly(13, 0), new TimeOnly(18, 0))])
            .Ok.ShouldBeTrue();

    [Fact]
    public void TryCreate_UnknownTimeZone_InvalidTimeZone()
        => Try(zone: "Mars/Olympus").Violations.ShouldContain(new Violation("timeZone", "invalid_time_zone"));

    [Fact]
    public void TryCreate_EmptyTimeZone_Required()
        => Try(zone: " ").Violations.ShouldContain(new Violation("timeZone", "required"));

    [Fact]
    public void TryCreate_HolidayOutOfSupportedRange_InvalidHoliday()
        => Try(holidays: [new DateOnly(1900, 1, 1)]).Violations.ShouldContain(new Violation("holidays", "invalid_holiday"));

    [Fact]
    public void TryCreate_ReportsEveryViolation()
    {
        var (ok, violations) = Try(zone: "Mars/Olympus", days: [], hours: []);

        ok.ShouldBeFalse();
        violations.Select(v => v.Field).ShouldBe(["timeZone", "workDays", "workHours"], ignoreOrder: true);
    }

    [Fact]
    public void Create_Invalid_ThrowsDomainException()
        => Should.Throw<DomainException>(() => WorkCalendar.Create("Europe/Kyiv", [], [Day], []));

    [Fact]
    public void Equality_IsStructuralAndIgnoresInputOrder()
    {
        var a = WorkCalendar.Create("Europe/Kyiv", [3, 1, 2], [Day], [new DateOnly(2026, 5, 1), new DateOnly(2026, 1, 1)]);
        var b = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 3], [Day], [new DateOnly(2026, 1, 1), new DateOnly(2026, 5, 1)]);

        a.ShouldBe(b);
        (a == b).ShouldBeTrue();
        a.GetHashCode().ShouldBe(b.GetHashCode());
    }

    [Fact]
    public void Equality_DiffersWhenAnyPartDiffers()
    {
        var baseline = WorkCalendar.Default;

        baseline.ShouldNotBe(WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4], [Day], []));
        baseline.ShouldNotBe(WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5], [Day], [new DateOnly(2026, 1, 1)]));
        baseline.ShouldNotBe(WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5], [new WorkInterval(new TimeOnly(10, 0), new TimeOnly(18, 0))], []));
    }
}
