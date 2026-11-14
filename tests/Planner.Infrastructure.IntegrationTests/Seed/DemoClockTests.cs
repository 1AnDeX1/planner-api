using Planner.Infrastructure.Persistence.Seed;

namespace Planner.Infrastructure.IntegrationTests.Seed;

/// <summary>Plan 12, test 1: the clock the demo feedback seed moves, and nothing else of the application's time.</summary>
public class DemoClockTests
{
    private static readonly DateTimeOffset Past = new(2026, 4, 3, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OtherPast = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

    private static bool IsNearTheRealTime(DateTimeOffset value) => (TimeProvider.System.GetUtcNow() - value).Duration() < TimeSpan.FromMinutes(1);

    [Fact]
    public void WithoutAt_TellsTheRealTime()
    {
        var clock = new DemoClock();

        IsNearTheRealTime(clock.GetUtcNow()).ShouldBeTrue();
    }

    [Fact]
    public void InsideAt_TellsTheMomentGiven_AndAfterDisposeTheRealTimeAgain()
    {
        var clock = new DemoClock();

        using (clock.At(Past))
        {
            clock.GetUtcNow().ShouldBe(Past);
        }

        IsNearTheRealTime(clock.GetUtcNow()).ShouldBeTrue();
    }

    [Fact]
    public void AMomentWithAnOffset_IsToldInUtc()
    {
        var clock = new DemoClock();

        using (clock.At(new DateTimeOffset(2026, 4, 3, 12, 30, 0, TimeSpan.FromHours(3))))
        {
            clock.GetUtcNow().Offset.ShouldBe(TimeSpan.Zero);
            clock.GetUtcNow().ShouldBe(Past);
        }
    }

    [Fact]
    public void NestedAt_RestoresTheOuterMoment()
    {
        var clock = new DemoClock();

        using (clock.At(Past))
        {
            using (clock.At(OtherPast))
            {
                clock.GetUtcNow().ShouldBe(OtherPast);
            }

            clock.GetUtcNow().ShouldBe(Past);
        }

        IsNearTheRealTime(clock.GetUtcNow()).ShouldBeTrue();
    }

    [Fact]
    public void DisposingTwice_DoesNotUndoTheOuterMoment()
    {
        var clock = new DemoClock();

        using (clock.At(Past))
        {
            var inner = clock.At(OtherPast);
            inner.Dispose();
            inner.Dispose();

            clock.GetUtcNow().ShouldBe(Past);
        }
    }

    [Fact]
    public async Task TwoParallelTasks_EachSeeTheirOwnTime_AndThePlainFlowSeesNeither()
    {
        var clock = new DemoClock();
        var bothSet = new TaskCompletionSource();
        var seen = 0;

        async Task<DateTimeOffset> Run(DateTimeOffset moment)
        {
            using var at = clock.At(moment);
            if (Interlocked.Increment(ref seen) == 2)
            {
                bothSet.SetResult();
            }

            // Both tasks have set their moment before either reads it back.
            await bothSet.Task;
            await Task.Yield();
            return clock.GetUtcNow();
        }

        var first = Task.Run(() => Run(Past), TestContext.Current.CancellationToken);
        var second = Task.Run(() => Run(OtherPast), TestContext.Current.CancellationToken);

        (await first).ShouldBe(Past);
        (await second).ShouldBe(OtherPast);
        IsNearTheRealTime(clock.GetUtcNow()).ShouldBeTrue();
    }

    [Fact]
    public async Task TheMoment_FollowsTheFlowAcrossAnAwait()
    {
        var clock = new DemoClock();

        using (clock.At(Past))
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            clock.GetUtcNow().ShouldBe(Past);
        }
    }

    [Fact]
    public void Timestamps_AreTheSystemsAndKeepRunning_WhateverTheMoment()
    {
        var clock = new DemoClock();
        var started = clock.GetTimestamp();

        using (clock.At(Past))
        {
            Thread.Sleep(15);
            clock.GetElapsedTime(started).ShouldBeGreaterThan(TimeSpan.FromMilliseconds(5));
        }

        clock.TimestampFrequency.ShouldBe(TimeProvider.System.TimestampFrequency);
        clock.LocalTimeZone.ShouldBe(TimeProvider.System.LocalTimeZone);
    }
}
