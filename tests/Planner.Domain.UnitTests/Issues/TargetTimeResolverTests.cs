using Planner.Domain.Issues;

namespace Planner.Domain.UnitTests.Issues;

public class TargetTimeResolverTests
{
    [Fact]
    public void Resolve_WorklogAndEstimate_TakesTheWorklog()
        => TargetTimeResolver.Resolve(90, 120).ShouldBe(new TargetTime(90, TargetSource.Worklog));

    [Fact]
    public void Resolve_OnlyAnEstimate_TakesTheEstimate()
        => TargetTimeResolver.Resolve(null, 120).ShouldBe(new TargetTime(120, TargetSource.Estimate));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Resolve_ZeroOrNegativeWorklog_FallsThroughToTheEstimate(int worklog)
        => TargetTimeResolver.Resolve(worklog, 60).ShouldBe(new TargetTime(60, TargetSource.Estimate));

    [Theory]
    [InlineData(null, null)]
    [InlineData(0, 0)]
    [InlineData(null, 0)]
    [InlineData(0, null)]
    [InlineData(-1, -1)]
    public void Resolve_NeitherAboveZero_HasNoTarget(int? worklog, int? estimate)
        => TargetTimeResolver.Resolve(worklog, estimate).ShouldBeNull();

    [Fact]
    public void Resolve_WorklogWithoutEstimate_TakesTheWorklog()
        => TargetTimeResolver.Resolve(1, null).ShouldBe(new TargetTime(1, TargetSource.Worklog));

    [Fact]
    public void EverySourceIsReachable()
    {
        var reached = new[]
        {
            TargetTimeResolver.Resolve(10, 10)!.Source,
            TargetTimeResolver.Resolve(null, 10)!.Source,
        };

        reached.OrderBy(source => source).ShouldBe(Enum.GetValues<TargetSource>().OrderBy(source => source));
    }
}
