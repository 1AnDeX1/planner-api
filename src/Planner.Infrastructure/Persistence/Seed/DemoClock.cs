namespace Planner.Infrastructure.Persistence.Seed;

/// <summary>
/// The clock of the application when <c>Seed:DemoFeedback</c> is on (plan 12). It tells the real time, except inside <see cref="At"/>:
/// there the use cases the seed calls see the moment the seed names, so that a forecast is made "as of" the day its issue was created
/// and nothing from the future gets into it. The moment lives in an <see cref="AsyncLocal{T}"/>: it follows the flow of the code that set
/// it, never another request or thread, and the seed runs before the application answers anything.
/// </summary>
/// <remarks>
/// Timers, timestamps (which the seed uses to measure how long it took) and the time zone are the system's: only "now" can be moved.
/// </remarks>
public sealed class DemoClock : TimeProvider
{
    private readonly AsyncLocal<DateTimeOffset?> _at = new();

    public override long TimestampFrequency => System.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => System.LocalTimeZone;

    public override DateTimeOffset GetUtcNow() => _at.Value ?? System.GetUtcNow();

    public override long GetTimestamp() => System.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => System.CreateTimer(callback, state, dueTime, period);

    /// <summary>
    /// "Now" is <paramref name="moment"/> until the returned scope is disposed, then what it was before (scopes nest). Must be disposed in
    /// the flow that created it (a <c>using</c> statement does that).
    /// </summary>
    public IDisposable At(DateTimeOffset moment)
    {
        var previous = _at.Value;
        _at.Value = moment.ToUniversalTime();
        return new Restore(this, previous);
    }

    private sealed class Restore : IDisposable
    {
        private readonly DateTimeOffset? _previous;

        public Restore(DemoClock clock, DateTimeOffset? previous)
        {
            _previous = previous;
            _clock = clock;
        }

        private DemoClock? _clock;

        public void Dispose()
        {
            if (_clock is { } owner)
            {
                owner._at.Value = _previous;
                _clock = null;
            }
        }
    }
}
