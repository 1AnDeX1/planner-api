using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Domain.UnitTests.Sync;

/// <summary>Plan 18, block 1: when a scheduled project is due.</summary>
[Trait("UC", "UC-09")]
public class SyncScheduleTests
{
    /// <summary>A Sunday.</summary>
    private static readonly DateTimeOffset Sunday = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);

    // The last byte of the id decides the slot.
    private static Guid IdWithSlot(int slot) => Guid.Parse($"0199a000-0000-7000-8000-0000000000{slot:x2}");

    [Theory]
    [InlineData(AutoSyncMode.Hourly, 60)]
    [InlineData(AutoSyncMode.Every6h, 360)]
    [InlineData(AutoSyncMode.Daily, 1440)]
    public void IncrementalDueAt_IsOneIntervalAfterTheLastSuccess_LessTheTolerance(AutoSyncMode mode, int minutes)
    {
        var last = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);

        SyncSchedule.IncrementalDueAt(mode, last, last).ShouldBe(last.AddMinutes(minutes) - SyncSchedule.Tolerance);
    }

    [Fact]
    public void IncrementalDueAt_ARunQueuedSecondsAfterATick_IsDueAtTheTickOneIntervalLater()
    {
        var tick = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);
        var queued = tick.AddSeconds(20);
        var nextTick = tick.AddHours(1);

        SyncSchedule.IncrementalDueAt(AutoSyncMode.Hourly, queued, nextTick).ShouldBe(nextTick);
        SyncSchedule.IncrementalDueAt(AutoSyncMode.Hourly, queued, nextTick.AddMinutes(-15))!.Value.ShouldBeGreaterThan(nextTick.AddMinutes(-15));
    }

    [Fact]
    public void IncrementalDueAt_WithoutASuccess_OrLongAfterOne_IsNow()
    {
        var now = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);

        SyncSchedule.IncrementalDueAt(AutoSyncMode.Daily, null, now).ShouldBe(now);
        SyncSchedule.IncrementalDueAt(AutoSyncMode.Hourly, now.AddDays(-3), now).ShouldBe(now);
    }

    [Fact]
    public void IncrementalDueAt_Off_IsNever()
    {
        SyncSchedule.IncrementalDueAt(AutoSyncMode.Off, null, Sunday).ShouldBeNull();
        SyncSchedule.Interval(AutoSyncMode.Off).ShouldBeNull();
    }

    [Theory]
    [InlineData(AutoSyncMode.Hourly, 0, 15)]
    [InlineData(AutoSyncMode.Hourly, 1, 30)]
    [InlineData(AutoSyncMode.Hourly, 2, 60)]
    [InlineData(AutoSyncMode.Hourly, 9, 60)]
    [InlineData(AutoSyncMode.Every6h, 1, 30)]
    [InlineData(AutoSyncMode.Every6h, 4, 240)]
    [InlineData(AutoSyncMode.Every6h, 5, 360)]
    [InlineData(AutoSyncMode.Daily, 1, 30)]
    [InlineData(AutoSyncMode.Daily, 2, 60)]
    [InlineData(AutoSyncMode.Daily, 3, 120)]
    [InlineData(AutoSyncMode.Daily, 6, 960)]
    [InlineData(AutoSyncMode.Daily, 7, 1440)]
    [InlineData(AutoSyncMode.Daily, int.MaxValue, 1440)]
    [InlineData(AutoSyncMode.Off, 3, 0)]
    public void RetryDelay_DoublesFromAQuarterOfAnHour_UpToTheIntervalOfTheMode(AutoSyncMode mode, int failures, int minutes)
        => SyncSchedule.RetryDelay(mode, failures).ShouldBe(TimeSpan.FromMinutes(minutes));

    [Fact]
    public void RetryNotBefore_CountsFromTheEndOfTheFailedRun_WithoutTheTolerance()
    {
        var failed = new DateTimeOffset(2026, 11, 24, 10, 0, 7, TimeSpan.Zero);

        SyncSchedule.RetryNotBefore(AutoSyncMode.Daily, failed, 2).ShouldBe(failed.AddHours(1));
        SyncSchedule.RetryNotBefore(AutoSyncMode.Daily, null, 2).ShouldBeNull();
        SyncSchedule.RetryNotBefore(AutoSyncMode.Off, failed, 2).ShouldBeNull();
    }

    [Theory]
    [InlineData("2026-11-29T00:00:00Z", "2026-11-29T00:00:00Z")]
    [InlineData("2026-11-29T23:59:59Z", "2026-11-29T00:00:00Z")]
    [InlineData("2026-12-05T23:59:59Z", "2026-11-29T00:00:00Z")]
    [InlineData("2026-11-28T12:00:00Z", "2026-11-22T00:00:00Z")]
    [InlineData("2026-11-29T01:00:00+02:00", "2026-11-22T00:00:00Z")]
    public void WeekStart_IsTheLatestSundayMidnightUtc(string now, string start)
        => SyncSchedule.WeekStart(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture))
            .ShouldBe(DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void FullOffset_SpreadsTheProjectsOverTheSlotsOfTheFirstFourHours()
    {
        var offsets = Enumerable.Range(0, 256).Select(last => SyncSchedule.FullOffset(IdWithSlot(last))).ToList();

        offsets.Distinct().Count().ShouldBe(SyncSchedule.FullSlots);
        offsets.Min().ShouldBe(TimeSpan.Zero);
        offsets.Max().ShouldBe(TimeSpan.FromHours(4) - SyncSchedule.FullSlotLength);
        offsets.ShouldAllBe(offset => offset.Ticks % SyncSchedule.FullSlotLength.Ticks == 0);
        SyncSchedule.FullOffset(IdWithSlot(3)).ShouldBe(TimeSpan.FromMinutes(45));
        SyncSchedule.FullOffset(IdWithSlot(19)).ShouldBe(TimeSpan.FromMinutes(45));
    }

    [Fact]
    public void IsFullDue_FromTheSlotUntilTheEndOfTheWindow_AndOnlyUntilItWasDone()
    {
        var project = IdWithSlot(2); // 00:30

        SyncSchedule.IsFullDue(project, Sunday.AddMinutes(29), false).ShouldBeFalse();
        SyncSchedule.IsFullDue(project, Sunday.AddMinutes(30), false).ShouldBeTrue();
        SyncSchedule.IsFullDue(project, Sunday.AddHours(6).AddSeconds(-1), false).ShouldBeTrue();
        SyncSchedule.IsFullDue(project, Sunday.AddHours(6), false).ShouldBeFalse();
        SyncSchedule.IsFullDue(project, Sunday.AddDays(1).AddMinutes(30), false).ShouldBeFalse();
        SyncSchedule.IsFullDue(project, Sunday.AddMinutes(30), true).ShouldBeFalse();
    }

    [Fact]
    public void NextFullAt_IsTheSlotOfThisWeekOrOfTheNext()
    {
        var project = IdWithSlot(2);
        var slot = Sunday.AddMinutes(30);

        SyncSchedule.NextFullAt(project, Sunday, false).ShouldBe(slot);
        SyncSchedule.NextFullAt(project, slot.AddMinutes(10), false).ShouldBe(slot.AddMinutes(10));
        SyncSchedule.NextFullAt(project, slot.AddMinutes(10), true).ShouldBe(slot.AddDays(7));
        SyncSchedule.NextFullAt(project, Sunday.AddDays(2), false).ShouldBe(slot.AddDays(7));

        // A successful manual full import before the slot counts for the week.
        SyncSchedule.NextFullAt(project, Sunday.AddMinutes(10), true).ShouldBe(slot.AddDays(7));
    }
}
