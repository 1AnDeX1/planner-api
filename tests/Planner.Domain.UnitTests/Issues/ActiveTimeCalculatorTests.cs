using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Issues;

public class ActiveTimeCalculatorTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static readonly Guid ToDo = Guid.NewGuid();
    private static readonly Guid InProgress = Guid.NewGuid();
    private static readonly Guid CodeReview = Guid.NewGuid();
    private static readonly Guid Blocked = Guid.NewGuid();
    private static readonly Guid Done = Guid.NewGuid();
    private static readonly Guid Reopened = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<Guid, StatusInfo> Statuses = new Dictionary<Guid, StatusInfo>
    {
        [ToDo] = new(ToDo, StatusRole.NotCounted, TrackerCategory.ToDo),
        [InProgress] = new(InProgress, StatusRole.InWork, TrackerCategory.InProgress),
        [CodeReview] = new(CodeReview, StatusRole.InWork, TrackerCategory.InProgress),
        [Blocked] = new(Blocked, StatusRole.Waiting, TrackerCategory.InProgress),
        [Done] = new(Done, StatusRole.NotCounted, TrackerCategory.Done),
        [Reopened] = new(Reopened, StatusRole.InWork, TrackerCategory.ToDo),
    };

    /// <summary>A local time of Europe/Kyiv as an instant.</summary>
    private static DateTimeOffset L(int year, int month, int day, int hour, int minute = 0)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }

    private static IntervalDraft InWork(DateTimeOffset start, DateTimeOffset? end, Guid? status = null)
        => new(status ?? InProgress, start, end, null);

    private static int Minutes(DateTimeOffset start, DateTimeOffset end, WorkCalendar? calendar = null)
        => ActiveTimeCalculator.Calculate([InWork(start, end)], Statuses, calendar ?? WorkCalendar.Default).ActiveMinutes;

    // 2026-03-02 is a Monday; Kyiv is on UTC+2 for the whole of that week.
    private static DateTimeOffset Mon(int hour, int minute = 0) => L(2026, 3, 2, hour, minute);

    private static DateTimeOffset Tue(int hour, int minute = 0) => L(2026, 3, 3, hour, minute);

    private static DateTimeOffset Fri(int hour, int minute = 0) => L(2026, 3, 6, hour, minute);

    private static DateTimeOffset Sat(int hour, int minute = 0) => L(2026, 3, 7, hour, minute);

    private static DateTimeOffset Sun(int hour, int minute = 0) => L(2026, 3, 8, hour, minute);

    private static DateTimeOffset NextMon(int hour, int minute = 0) => L(2026, 3, 9, hour, minute);

    [Fact]
    public void Calculate_MondayEveningToTuesdayMorning_CountsBothEdges()
        => Minutes(Mon(17, 30), Tue(9, 30)).ShouldBe(60);

    [Fact]
    public void Calculate_FridayToMonday_SkipsTheWeekend()
        => Minutes(Fri(17), NextMon(10)).ShouldBe(120);

    [Fact]
    public void Calculate_WeekendOnly_IsZero()
        => Minutes(Sat(10), Sun(18)).ShouldBe(0);

    [Fact]
    public void Calculate_HolidayOnAWorkingDay_IsZero()
    {
        var calendar = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5], [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(18, 0))], [new DateOnly(2026, 3, 3)]);

        Minutes(Tue(10), Tue(17), calendar).ShouldBe(0);
        Minutes(Mon(17), Tue(10), calendar).ShouldBe(60);
    }

    [Fact]
    public void Calculate_WholeWorkingDayAndMore_IsTheLengthOfTheWorkDay()
        => Minutes(Mon(8), Mon(20)).ShouldBe(540);

    [Fact]
    public void Calculate_TwoWindows_CountsTheOverlapWithEach()
    {
        var calendar = WorkCalendar.Create(
            "Europe/Kyiv",
            [1, 2, 3, 4, 5],
            [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(13, 0)), new WorkInterval(new TimeOnly(14, 0), new TimeOnly(18, 0))],
            []);

        Minutes(Mon(12), Mon(15), calendar).ShouldBe(120);
    }

    [Fact]
    public void Calculate_IntervalBetweenWindows_IsZero()
        => Minutes(Mon(19), Tue(8)).ShouldBe(0);

    [Fact]
    public void Calculate_SeveralWeeks_MatchesAManualCount()
    {
        // Monday 2026-03-02 09:00 .. Monday 2026-03-23 18:00: 3 full weeks + 1 day = 16 working days.
        Minutes(Mon(9), L(2026, 3, 23, 18)).ShouldBe(16 * 540);
    }

    [Fact]
    public void Calculate_DaylightSavingStart_UsesTheRealLengthOfTheWindow()
    {
        var calendar = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5, 6, 7], [new WorkInterval(new TimeOnly(0, 0), new TimeOnly(6, 0))], []);

        // 2027-03-28, 03:00 -> 04:00: the night of the window is an hour shorter.
        Minutes(L(2027, 3, 27, 22), L(2027, 3, 28, 6), calendar).ShouldBe(300);
    }

    [Fact]
    public void Calculate_DaylightSavingEnd_UsesTheRealLengthOfTheWindow()
    {
        var calendar = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5, 6, 7], [new WorkInterval(new TimeOnly(0, 0), new TimeOnly(6, 0))], []);

        // 2027-10-31, 04:00 -> 03:00: the night of the window is an hour longer.
        Minutes(L(2027, 10, 30, 22), L(2027, 10, 31, 6), calendar).ShouldBe(420);
    }

    [Fact]
    public void Calculate_WindowStartingInsideTheSpringGap_IsShiftedForward()
    {
        // 03:30 does not exist on 2027-03-28 (03:00 jumps to 04:00): the window becomes 04:30-05:00.
        var calendar = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5, 6, 7], [new WorkInterval(new TimeOnly(3, 30), new TimeOnly(5, 0))], []);

        Minutes(L(2027, 3, 28, 0), L(2027, 3, 28, 12), calendar).ShouldBe(30);
        Minutes(L(2027, 3, 27, 0), L(2027, 3, 27, 12), calendar).ShouldBe(90);
    }

    [Fact]
    public void Calculate_WindowInsideTheRepeatedHour_UsesTheFirstOccurrence()
    {
        // 03:30 happens twice on 2027-10-31; the first (summer time) one is taken: 03:30 EEST -> 05:00 EET = 2.5 h.
        var calendar = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4, 5, 6, 7], [new WorkInterval(new TimeOnly(3, 30), new TimeOnly(5, 0))], []);

        Minutes(L(2027, 10, 31, 0), L(2027, 10, 31, 12), calendar).ShouldBe(150);
    }

    [Fact]
    public void Calculate_IntervalGivenInUtc_IsCountedInTheCalendarTimeZone()
    {
        // 15:30Z .. 07:30Z next day is 17:30 .. 09:30 in Kyiv (UTC+2): 60 working minutes, not the 150 a UTC calendar would give.
        var start = new DateTimeOffset(2026, 3, 2, 15, 30, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 3, 3, 7, 30, 0, TimeSpan.Zero);

        Minutes(start, end).ShouldBe(60);
    }

    [Fact]
    public void Calculate_CalendarInAnotherTimeZone_UsesIt()
    {
        var calendar = WorkCalendar.Create("America/New_York", [1, 2, 3, 4, 5], [new WorkInterval(new TimeOnly(9, 0), new TimeOnly(17, 0))], []);

        // 14:00Z-22:00Z on 2026-03-02 is 09:00-17:00 in New York (UTC-5).
        Minutes(
            new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 2, 22, 0, 0, TimeSpan.Zero),
            calendar).ShouldBe(480);
    }

    [Fact]
    public void Calculate_OnlyInWorkIntervalsCount()
    {
        IntervalDraft[] intervals =
        [
            new(ToDo, Mon(9), Mon(10), null),
            new(InProgress, Mon(10), Mon(12), null),
            new(Blocked, Mon(12), Mon(14), null),
            new(CodeReview, Mon(14), Mon(15), null),
            new(Done, Mon(15), null, null),
        ];

        var result = ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default);

        result.ActiveMinutes.ShouldBe(180);
        result.MinutesPerInterval.ShouldBe([0, 120, 0, 60, 0]);
    }

    [Fact]
    public void Calculate_OpenInterval_AddsNoMinutes()
    {
        var result = ActiveTimeCalculator.Calculate([InWork(Mon(10), null)], Statuses, WorkCalendar.Default);

        result.ActiveMinutes.ShouldBe(0);
        result.MinutesPerInterval.ShouldBe([0]);
        result.Episodes.ShouldBe(0);
    }

    [Fact]
    public void Calculate_NoIntervals_IsEmpty()
    {
        var result = ActiveTimeCalculator.Calculate([], Statuses, WorkCalendar.Default);

        result.ActiveMinutes.ShouldBe(0);
        result.Episodes.ShouldBe(0);
        result.Reopened.ShouldBeFalse();
        result.MinutesPerInterval.ShouldBeEmpty();
    }

    [Fact]
    public void Calculate_TotalIsRoundedOnce_AwayFromZero()
    {
        // Two half-minute intervals: the total is 1 minute, while rounding each one gives 2.
        IntervalDraft[] intervals =
        [
            InWork(Mon(10), Mon(10).AddSeconds(30)),
            InWork(Mon(11), Mon(11).AddSeconds(30)),
        ];

        var result = ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default);

        result.ActiveMinutes.ShouldBe(1);
        result.MinutesPerInterval.ShouldBe([1, 1]);
    }

    [Fact]
    public void Calculate_Episodes_CountsMaximalRunsOfInWorkIntervals()
    {
        // todo -> in progress -> review (in work) -> blocked (waiting) -> in progress -> done
        IntervalDraft[] intervals =
        [
            new(ToDo, Mon(9), Mon(10), null),
            new(InProgress, Mon(10), Mon(12), null),
            new(CodeReview, Mon(12), Mon(13), null),
            new(Blocked, Mon(13), Mon(14), null),
            new(InProgress, Mon(14), Mon(16), null),
            new(Done, Mon(16), null, null),
        ];

        ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default).Episodes.ShouldBe(2);
    }

    [Fact]
    public void Calculate_Episodes_NeighbouringInWorkIntervalsOfDifferentPeople_AreOneEpisode()
    {
        var bob = Guid.NewGuid();
        IntervalDraft[] intervals =
        [
            new(InProgress, Mon(10), Mon(12), null),
            new(InProgress, Mon(12), Mon(14), bob),
            new(Done, Mon(14), null, null),
        ];

        ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default).Episodes.ShouldBe(1);
    }

    [Fact]
    public void Calculate_Episodes_OpenInWorkIntervalDoesNotFormAnEpisode()
    {
        IntervalDraft[] intervals =
        [
            new(InProgress, Mon(10), Mon(12), null),
            new(Blocked, Mon(12), Mon(13), null),
            new(InProgress, Mon(13), null, null),
        ];

        ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default).Episodes.ShouldBe(1);
    }

    [Fact]
    public void Calculate_Reopened_DoneThenInWorkThenDone_IsTrue()
    {
        IntervalDraft[] intervals =
        [
            new(ToDo, Mon(9), Mon(10), null),
            new(InProgress, Mon(10), Mon(12), null),
            new(Done, Mon(12), Mon(13), null),
            new(Reopened, Mon(13), Mon(15), null),
            new(Done, Mon(15), null, null),
        ];

        var result = ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default);

        result.Reopened.ShouldBeTrue();
        result.Episodes.ShouldBe(2);
    }

    [Fact]
    public void Calculate_Reopened_DoneThenOpenNonDoneInterval_IsTrue()
    {
        IntervalDraft[] intervals = [new(Done, Mon(9), Mon(10), null), new(ToDo, Mon(10), null, null)];

        ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default).Reopened.ShouldBeTrue();
    }

    [Fact]
    public void Calculate_Reopened_StraightToDone_IsFalse()
    {
        IntervalDraft[] intervals =
        [
            new(ToDo, Mon(9), Mon(10), null),
            new(InProgress, Mon(10), Mon(12), null),
            new(Done, Mon(12), null, null),
        ];

        ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default).Reopened.ShouldBeFalse();
    }

    [Fact]
    public void Calculate_UnknownStatus_Throws()
    {
        var unknown = Guid.NewGuid();
        IntervalDraft[] intervals = [new(InProgress, Mon(10), Mon(11), null), new(unknown, Mon(11), null, null)];

        Should.Throw<ArgumentException>(() => ActiveTimeCalculator.Calculate(intervals, Statuses, WorkCalendar.Default));
    }
}
