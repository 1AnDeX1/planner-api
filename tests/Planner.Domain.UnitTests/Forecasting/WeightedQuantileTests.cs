using Planner.Domain.Forecasting.Statistics;

namespace Planner.Domain.UnitTests.Forecasting;

public class WeightedQuantileTests
{
    private const double Tolerance = 1e-12;

    private static readonly double[] Levels = [0.15, 0.50, 0.85];

    [Fact]
    public void Compute_ThreeEqualWeights_PositionsAreMiddlesOfTheThirds()
    {
        var third = 1.0 / 3.0;
        var items = new[] { new WeightedValue(10, 1, third), new WeightedValue(20, 2, third), new WeightedValue(30, 3, third) };

        // c = [1/6, 1/2, 5/6]: 0.15 is left of the first position, 0.85 is right of the last one.
        var result = WeightedQuantile.Compute(items, Levels);

        result[0].ShouldBe(10, Tolerance);
        result[1].ShouldBe(20, Tolerance);
        result[2].ShouldBe(30, Tolerance);
    }

    [Fact]
    public void Compute_TwoUnequalWeights_InterpolatesBetweenThePositions()
    {
        var items = new[] { new WeightedValue(100, 1, 0.75), new WeightedValue(200, 2, 0.25) };

        // c = [0.375, 0.875]
        var result = WeightedQuantile.Compute(items, Levels);

        result[0].ShouldBe(100, Tolerance);
        result[1].ShouldBe(125, Tolerance);
        result[2].ShouldBe(195, Tolerance);
    }

    [Fact]
    public void Compute_OneValue_EveryQuantileIsThatValue()
    {
        var result = WeightedQuantile.Compute([new WeightedValue(42, 1, 1.0)], Levels);

        result.ShouldBe([42.0, 42.0, 42.0]);
    }

    [Fact]
    public void Compute_RepeatedValues_ReturnTheRepeatedValue()
    {
        var third = 1.0 / 3.0;
        var items = new[] { new WeightedValue(10, 1, third), new WeightedValue(10, 2, third), new WeightedValue(20, 3, third) };

        var result = WeightedQuantile.Compute(items, Levels);

        result[0].ShouldBe(10, Tolerance);
        result[1].ShouldBe(10, Tolerance);
        result[2].ShouldBe(20, Tolerance);
    }

    [Fact]
    public void Compute_EqualValues_AreOrderedByRank()
    {
        // By rank the order is B (0.5), A (0.2), C: positions 0.25, 0.6, 0.85, so 0.7 is 40% of the way from 10 to 20 ... of the gap 0.6..0.85.
        // By the order of the input it would be A, B, C and the answer 16.25.
        var items = new[]
        {
            new WeightedValue(10, 2, 0.2),
            new WeightedValue(10, 1, 0.5),
            new WeightedValue(20, 3, 0.3),
        };

        WeightedQuantile.Compute(items, 0.7).ShouldBe(14.0, Tolerance);
    }

    [Fact]
    public void Compute_ValuesInAnyOrder_AreSorted()
    {
        var third = 1.0 / 3.0;
        var items = new[] { new WeightedValue(30, 3, third), new WeightedValue(10, 1, third), new WeightedValue(20, 2, third) };

        WeightedQuantile.Compute(items, 0.5).ShouldBe(20, Tolerance);
    }

    [Fact]
    public void Compute_NoValues_Throws()
        => Should.Throw<ArgumentException>(() => WeightedQuantile.Compute([], 0.5));

    [Theory]
    [InlineData(2.5, 3)]
    [InlineData(3.5, 4)]
    [InlineData(2.4999999, 2)]
    [InlineData(0.5, 1)]
    [InlineData(0.49, 0)]
    [InlineData(7.0, 7)]
    [InlineData(1049.5, 1050)]
    public void RoundHalfAwayFromZero_RoundsHalvesUp_NotToEven(double value, int expected)
        => WeightedQuantile.RoundHalfAwayFromZero(value).ShouldBe(expected);
}
