using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>The generator's own working calendar: Europe/Kyiv, Monday to Friday, 09:00-18:00.</summary>
public class WorkClockTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private readonly WorkClock _clock = new();

    private static DateTimeOffset Local(int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }

    // 2026-10-05 is a Monday; 2026-10-02 a Friday; 2026-10-03 a Saturday.

    [Fact]
    public void AddWorkingMinutes_FridayEvening_ContinuesOnMonday()
        => _clock.AddWorkingMinutes(Local(2026, 10, 2, 17, 0), 120).ShouldBe(Local(2026, 10, 5, 10, 0));

    [Fact]
    public void AddWorkingMinutes_EndsExactlyAtTheEndOfTheWindow_StaysOnThatDayAt1800()
    {
        _clock.AddWorkingMinutes(Local(2026, 10, 5, 16, 0), 120).ShouldBe(Local(2026, 10, 5, 18, 0));
        _clock.AddWorkingMinutes(Local(2026, 10, 5, 9, 0), 540).ShouldBe(Local(2026, 10, 5, 18, 0));
    }

    [Fact]
    public void AddWorkingMinutes_OneMinuteOverTheWindow_SpillsToTheNextWorkingDay()
        => _clock.AddWorkingMinutes(Local(2026, 10, 5, 9, 0), 541).ShouldBe(Local(2026, 10, 6, 9, 1));

    [Fact]
    public void AddWorkingMinutes_AWholeWorkingWeek_EndsFridayAt1800()
    {
        _clock.AddWorkingMinutes(Local(2026, 10, 5, 9, 0), 5 * 540).ShouldBe(Local(2026, 10, 9, 18, 0));
        _clock.AddWorkingMinutes(Local(2026, 10, 5, 9, 0), (5 * 540) + 1).ShouldBe(Local(2026, 10, 12, 9, 1));
    }

    [Fact]
    public void AddWorkingMinutes_StartOutsideWorkingTime_CountsFromTheNextWorkingMinute()
    {
        _clock.AddWorkingMinutes(Local(2026, 10, 3, 10, 0), 30).ShouldBe(Local(2026, 10, 5, 9, 30));
        _clock.AddWorkingMinutes(Local(2026, 10, 5, 7, 15), 30).ShouldBe(Local(2026, 10, 5, 9, 30));
        _clock.AddWorkingMinutes(Local(2026, 10, 5, 19, 0), 30).ShouldBe(Local(2026, 10, 6, 9, 30));
    }

    [Fact]
    public void AddWorkingMinutes_AcrossTheSpringClockChange_CountsLocalWorkingTime()
    {
        // Kyiv moves to summer time on Sunday 2027-03-28: Friday is UTC+2, Monday UTC+3.
        var end = _clock.AddWorkingMinutes(Local(2027, 3, 26, 17, 0), 120);

        end.ShouldBe(Local(2027, 3, 29, 10, 0));
        end.UtcDateTime.ShouldBe(new DateTime(2027, 3, 29, 7, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void AddWorkingMinutes_AcrossTheAutumnClockChange_CountsLocalWorkingTime()
    {
        // Back to winter time on Sunday 2027-10-31: Friday is UTC+3, Monday UTC+2.
        var end = _clock.AddWorkingMinutes(Local(2027, 10, 29, 17, 0), 120);

        end.ShouldBe(Local(2027, 11, 1, 10, 0));
        end.UtcDateTime.ShouldBe(new DateTime(2027, 11, 1, 8, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void AddWorkingMinutes_Zero_ReturnsTheStart()
        => _clock.AddWorkingMinutes(Local(2026, 10, 3, 10, 0), 0).ShouldBe(Local(2026, 10, 3, 10, 0));

    [Fact]
    public void AddWorkingMinutes_Negative_Throws()
        => Should.Throw<ArgumentOutOfRangeException>(() => _clock.AddWorkingMinutes(Local(2026, 10, 5, 9, 0), -1));

    [Theory]
    [InlineData(2026, 10, 5, 12, 34, 2026, 10, 5, 12, 34)] // inside a window: unchanged
    [InlineData(2026, 10, 5, 9, 0, 2026, 10, 5, 9, 0)]
    [InlineData(2026, 10, 5, 17, 59, 2026, 10, 5, 17, 59)]
    [InlineData(2026, 10, 5, 8, 0, 2026, 10, 5, 9, 0)] // before the window
    [InlineData(2026, 10, 5, 18, 0, 2026, 10, 6, 9, 0)] // the window is half-open
    [InlineData(2026, 10, 2, 18, 0, 2026, 10, 5, 9, 0)] // Friday evening
    [InlineData(2026, 10, 3, 10, 0, 2026, 10, 5, 9, 0)] // Saturday
    [InlineData(2026, 10, 4, 23, 59, 2026, 10, 5, 9, 0)] // Sunday
    public void NextWorkingMinute_MovesOutOfNonWorkingTime(int y, int mo, int d, int h, int mi, int ey, int emo, int ed, int eh, int emi)
        => _clock.NextWorkingMinute(Local(y, mo, d, h, mi)).ShouldBe(Local(ey, emo, ed, eh, emi));
}
