using Planner.Domain.Issues;

namespace Planner.Domain.UnitTests.Issues;

public class StoryPointsResolverTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hours) => T0.AddHours(hours);

    [Fact]
    public void AtWorkStart_NoChanges_ReturnsTheValueAtCreation()
        => StoryPointsResolver.AtWorkStart(3m, [], At(5)).ShouldBe(3m);

    [Fact]
    public void AtWorkStart_NoChangesAndNoValue_ReturnsNull()
        => StoryPointsResolver.AtWorkStart(null, [], At(5)).ShouldBeNull();

    [Fact]
    public void AtWorkStart_WorkNeverStarted_ReturnsTheValueAtCreation()
        => StoryPointsResolver.AtWorkStart(3m, [(At(1), 5m)], null).ShouldBe(3m);

    [Fact]
    public void AtWorkStart_ChangeBeforeWorkStart_IsUsed()
        => StoryPointsResolver.AtWorkStart(3m, [(At(1), 5m)], At(5)).ShouldBe(5m);

    [Fact]
    public void AtWorkStart_LastChangeBeforeWorkStart_Wins()
        => StoryPointsResolver.AtWorkStart(1m, [(At(1), 2m), (At(3), 8m), (At(4), 13m)], At(5)).ShouldBe(13m);

    [Fact]
    public void AtWorkStart_ChangeExactlyAtWorkStart_IsUsed()
        => StoryPointsResolver.AtWorkStart(3m, [(At(5), 8m)], At(5)).ShouldBe(8m);

    [Fact]
    public void AtWorkStart_ChangesAfterWorkStart_AreIgnored()
        => StoryPointsResolver.AtWorkStart(3m, [(At(1), 5m), (At(6), 13m)], At(5)).ShouldBe(5m);

    [Fact]
    public void AtWorkStart_AllChangesAfterWorkStart_ReturnsTheValueAtCreation()
        => StoryPointsResolver.AtWorkStart(3m, [(At(6), 13m)], At(5)).ShouldBe(3m);

    [Fact]
    public void AtWorkStart_UnsortedChanges_AreOrderedByTime()
        => StoryPointsResolver.AtWorkStart(1m, [(At(4), 13m), (At(1), 2m), (At(3), 8m)], At(5)).ShouldBe(13m);

    [Fact]
    public void AtWorkStart_ChangeToNoValue_ClearsThePoints()
        => StoryPointsResolver.AtWorkStart(3m, [(At(1), null)], At(5)).ShouldBeNull();

    [Fact]
    public void AtWorkStart_ChangesAtTheSameTime_TheLaterOneWins()
        => StoryPointsResolver.AtWorkStart(3m, [(At(1), 5m), (At(1), 8m)], At(5)).ShouldBe(8m);
}
