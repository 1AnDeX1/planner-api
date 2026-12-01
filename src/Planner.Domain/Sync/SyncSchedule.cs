using Planner.Domain.Projects;

namespace Planner.Domain.Sync;

/// <summary>
/// When a scheduled project is due (plan 18). Pure functions of the times given; every time is UTC.
/// <para>
/// <b>Incremental:</b> one interval after the last successful import was queued.
/// </para>
/// <para>
/// <b>After a failed run of the schedule</b> no incremental import is started for the project until <see cref="RetryDelay"/> has passed
/// since that run ended. The weekly import does not wait: it is tried once in its window. A failure never changes the mode.
/// </para>
/// <para>
/// <b>Weekly full:</b> a window of six hours from Sunday 00:00. The projects are spread over the first four hours of it in
/// <see cref="FullSlots"/> slots (a slot comes from the id of the project, so it is the same every week); the rest of the window is for
/// the projects that were busy at their slot.
/// </para>
/// </summary>
public static class SyncSchedule
{
    /// <summary>
    /// Taken off the interval, so that a run queued a few seconds after a tick of the job is due again at the tick that is one interval
    /// later, not at the one after it.
    /// </summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

    public const int FullSlots = 16;

    public static readonly TimeSpan FullSlotLength = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan FullWindow = TimeSpan.FromHours(6);

    /// <summary>The unit of the pause after a failed run: it doubles with every failure in a row.</summary>
    public static readonly TimeSpan RetryStep = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    /// <summary>The time between two incremental imports, or null when the project is not scheduled.</summary>
    public static TimeSpan? Interval(AutoSyncMode mode) => mode switch
    {
        AutoSyncMode.Hourly => TimeSpan.FromHours(1),
        AutoSyncMode.Every6h => TimeSpan.FromHours(6),
        AutoSyncMode.Daily => TimeSpan.FromDays(1),
        _ => null,
    };

    /// <summary>
    /// The pause after a failed run of the schedule: <c>min(interval of the mode, 15 min × 2^consecutiveFailures)</c>; none when the
    /// project is not scheduled.
    /// </summary>
    public static TimeSpan RetryDelay(AutoSyncMode mode, int consecutiveFailures)
    {
        if (Interval(mode) is not { } interval)
        {
            return TimeSpan.Zero;
        }

        // The doubling stops long after the longest interval, so that a count of any size cannot overflow.
        var delay = RetryStep * Math.Pow(2, Math.Clamp(consecutiveFailures, 0, 20));
        return delay < interval ? delay : interval;
    }

    /// <summary>
    /// The earliest moment the schedule may start an incremental import of the project after its latest failed run ended at
    /// <paramref name="lastScheduledFailureAt"/>; null when there is nothing to wait for. Exact: the interval's tolerance is not taken off.
    /// </summary>
    public static DateTimeOffset? RetryNotBefore(AutoSyncMode mode, DateTimeOffset? lastScheduledFailureAt, int consecutiveFailures)
        => lastScheduledFailureAt is { } failed && Interval(mode) is not null
            ? failed + RetryDelay(mode, consecutiveFailures)
            : null;

    /// <summary>
    /// The earliest moment an incremental import is due (<paramref name="now"/> when it already is, or when there has been no successful
    /// import to count from); null when the project is not scheduled.
    /// </summary>
    public static DateTimeOffset? IncrementalDueAt(AutoSyncMode mode, DateTimeOffset? lastSuccessQueuedAt, DateTimeOffset now)
    {
        if (Interval(mode) is not { } interval)
        {
            return null;
        }

        if (lastSuccessQueuedAt is not { } last)
        {
            return now;
        }

        var due = last + interval - Tolerance;
        return due > now ? due : now;
    }

    /// <summary>The latest Sunday 00:00 UTC that is not after <paramref name="now"/>.</summary>
    public static DateTimeOffset WeekStart(DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        var midnight = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
        return midnight.AddDays(-(int)midnight.DayOfWeek);
    }

    /// <summary>How long after <see cref="WeekStart"/> the weekly import of the project is due.</summary>
    public static TimeSpan FullOffset(Guid projectId)
    {
        // The last byte of the textual form: random in a UUID v7, whose first bytes are the time of creation.
        Span<byte> bytes = stackalloc byte[16];
        projectId.TryWriteBytes(bytes, bigEndian: true, out _);
        return FullSlotLength * (bytes[15] % FullSlots);
    }

    /// <summary>Whether the weekly import of the project is due now. <paramref name="doneThisWeek"/>: it was attempted or a full import has succeeded since the week began.</summary>
    public static bool IsFullDue(Guid projectId, DateTimeOffset now, bool doneThisWeek)
    {
        var start = WeekStart(now);
        return !doneThisWeek && now >= start + FullOffset(projectId) && now < start + FullWindow;
    }

    /// <summary>The next moment the weekly import of the project is due (<paramref name="now"/> when it is due already).</summary>
    public static DateTimeOffset NextFullAt(Guid projectId, DateTimeOffset now, bool doneThisWeek)
    {
        if (IsFullDue(projectId, now, doneThisWeek))
        {
            return now;
        }

        var thisWeek = WeekStart(now) + FullOffset(projectId);
        return now < thisWeek && !doneThisWeek ? thisWeek : thisWeek + Week;
    }
}
