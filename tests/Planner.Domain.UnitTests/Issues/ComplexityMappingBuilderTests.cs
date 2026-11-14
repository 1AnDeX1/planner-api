using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Issues;

public class ComplexityMappingBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private const decimal Top = 99999.99m;

    private static ComplexityRule Rule(decimal from, decimal to, int level) => new(from, to, level);

    private static ComplexityMapping Build(params decimal[] values) => ComplexityMappingBuilder.Build(values, Now);

    [Fact]
    public void Build_Example1_RanksOfFibonacciLikeSample()
    {
        var mapping = Build(1, 1, 2, 3, 3, 5, 8, 8);

        mapping.Rules.ShouldBe([Rule(0, 1, 2), Rule(2, 2, 4), Rule(3, 4, 6), Rule(5, 7, 7), Rule(8, Top, 9)]);
        mapping.Map(4).ShouldBe(6);
        mapping.Map(6).ShouldBe(7);
        mapping.Map(100).ShouldBe(9);
    }

    [Fact]
    public void Build_Example2_OneToTwentyMergesNeighboursWithTheSameLevel()
    {
        var mapping = Build(Enumerable.Range(1, 20).Select(i => (decimal)i).ToArray());

        mapping.Rules.ShouldBe(
        [
            Rule(0, 1, 1), Rule(2, 3, 2), Rule(4, 6, 3), Rule(7, 8, 4), Rule(9, 10, 5),
            Rule(11, 12, 6), Rule(13, 14, 7), Rule(15, 17, 8), Rule(18, 19, 9), Rule(20, Top, 10),
        ]);
    }

    [Fact]
    public void Build_Example3_SingleDistinctValueGivesOneRuleOverTheWholeScale()
        => Build(3, 3, 3, 3, 3).Rules.ShouldBe([Rule(0, Top, 6)]);

    [Fact]
    public void Build_Example4_FractionalSampleUsesStepOfOneHundredth()
    {
        var mapping = Build(0.5m, 1m, 1.5m, 2m, 3m);

        mapping.Rules.ShouldBe([Rule(0, 0.99m, 2), Rule(1, 1.49m, 4), Rule(1.5m, 1.99m, 6), Rule(2, 2.99m, 7), Rule(3, Top, 9)]);
        mapping.Map(1.25m).ShouldBe(4);
        mapping.Map(0.5m).ShouldBe(2);
    }

    [Fact]
    public void Build_IntegerSampleStoredWithTrailingZeros_IsStillInteger()
        => Build(1.0m, 2.00m, 3m, 5m, 8m).Rules.Zip(Build(1.0m, 2.00m, 3m, 5m, 8m).Rules.Skip(1), (a, b) => b.From - a.To).ShouldAllBe(gap => gap == 1m);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void Build_FewerThanMinSamples_IsEmpty(int count)
    {
        var mapping = Build(Enumerable.Repeat(3m, count).ToArray());

        mapping.ShouldBe(ComplexityMapping.Empty);
        mapping.Rules.ShouldBeEmpty();
    }

    [Fact]
    public void Build_ExactlyMinSamples_Builds()
    {
        ComplexityMappingBuilder.MinSamples.ShouldBe(5);

        Build(1, 2, 3, 4, 5).Rules.ShouldNotBeEmpty();
    }

    [Fact]
    public void Build_SetsAutoSourceAndBuildTime()
    {
        var mapping = Build(1, 2, 3, 5, 8);

        mapping.Source.ShouldBe(ComplexitySource.Auto);
        mapping.BuiltAt.ShouldBe(Now);
    }

    [Fact]
    public void Build_IsIndependentOfInputOrder()
        => Build(8, 3, 1, 5, 3, 8, 1, 2).ShouldBe(Build(1, 1, 2, 3, 3, 5, 8, 8));

    [Theory]
    [InlineData(new[] { 1, 1, 2, 3, 3, 5, 8, 8 })]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 })]
    [InlineData(new[] { 3, 3, 3, 3, 3 })]
    [InlineData(new[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 100 })]
    [InlineData(new[] { 2, 3, 5, 8, 13, 21, 34, 55 })]
    public void Build_CoversTheWholeScaleWithoutGapsOrOverlaps(int[] sample)
    {
        var rules = Build(sample.Select(v => (decimal)v).ToArray()).Rules;

        rules[0].From.ShouldBe(0m);
        rules[^1].To.ShouldBe(Top);
        for (var i = 1; i < rules.Count; i++)
        {
            rules[i].From.ShouldBe(rules[i - 1].To + 1m);
            rules[i].Level.ShouldBeGreaterThan(rules[i - 1].Level);
        }

        rules.ShouldAllBe(rule => rule.Level >= 1 && rule.Level <= 10 && rule.From <= rule.To);
    }

    [Fact]
    public void Build_CoversTheWholeScale_ForFractionalSamplesWithStepOfOneHundredth()
    {
        var rules = Build(0.25m, 0.5m, 0.75m, 1m, 2.5m, 3m).Rules;

        rules[0].From.ShouldBe(0m);
        rules[^1].To.ShouldBe(Top);
        for (var i = 1; i < rules.Count; i++)
        {
            rules[i].From.ShouldBe(rules[i - 1].To + 0.01m);
        }
    }

    [Fact]
    public void Map_AtRuleBoundaries_ReturnsTheLevelOfThatRule()
    {
        var mapping = Build(1, 1, 2, 3, 3, 5, 8, 8);

        mapping.Map(0).ShouldBe(2);
        mapping.Map(1).ShouldBe(2);
        mapping.Map(2).ShouldBe(4);
        mapping.Map(3).ShouldBe(6);
        mapping.Map(4).ShouldBe(6);
        mapping.Map(5).ShouldBe(7);
        mapping.Map(7).ShouldBe(7);
        mapping.Map(8).ShouldBe(9);
        mapping.Map(Top).ShouldBe(9);
        mapping.Map(null).ShouldBeNull();
    }

    [Fact]
    public void Build_LevelExactlyBetweenTwoIntegers_RoundsAwayFromZero()
    {
        // n = 18: two 1s, two 2s and the distinct values 3..16.
        // F(1) = 1/18 -> 1 + 0.5 = 1.5 -> 2; F(2) = 3/18 -> 1 + 1.5 = 2.5 -> 3 (banker's rounding would give 2).
        var sample = Enumerable.Repeat(1m, 2).Concat(Enumerable.Repeat(2m, 2)).Concat(Enumerable.Range(3, 14).Select(i => (decimal)i)).ToArray();

        var mapping = Build(sample);

        mapping.Map(1).ShouldBe(2);
        mapping.Map(2).ShouldBe(3);
    }
}
