using Planner.Domain.Issues;

namespace Planner.Domain.UnitTests.Issues;

public class StoryPointsResolverTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Resolve_AValueAtCreation_IsTheCreationValue_AndLaterChangesAreIgnored()
    {
        var result = StoryPointsResolver.Resolve(3m, [(T0.AddDays(1), 5m), (T0.AddDays(2), 8m)]);

        result.ShouldBe(new StoryPointsAtCreation(3m, StoryPointsOrigin.Creation));
    }

    [Fact]
    public void Resolve_EmptyAtCreation_TakesTheFirstValueEverSet()
    {
        var result = StoryPointsResolver.Resolve(null, [(T0.AddDays(3), 8m), (T0.AddDays(1), 5m)]);

        result.ShouldBe(new StoryPointsAtCreation(5m, StoryPointsOrigin.FirstSet));
    }

    [Fact]
    public void Resolve_EmptyAtCreation_SkipsChangesThatClearTheValue()
    {
        var result = StoryPointsResolver.Resolve(null, [(T0.AddDays(1), null), (T0.AddDays(2), 2m)]);

        result.ShouldBe(new StoryPointsAtCreation(2m, StoryPointsOrigin.FirstSet));
    }

    [Fact]
    public void Resolve_NeverSet_IsNone()
        => StoryPointsResolver.Resolve(null, []).ShouldBe(StoryPointsAtCreation.None);

    [Fact]
    public void Resolve_TheCurrentValueIsNotAnInput_SoItCanNeverLeakIn()
    {
        // The signature has no "current" value: with no creation value and no change there is nothing to take.
        StoryPointsResolver.Resolve(null, []).Value.ShouldBeNull();
    }
}
