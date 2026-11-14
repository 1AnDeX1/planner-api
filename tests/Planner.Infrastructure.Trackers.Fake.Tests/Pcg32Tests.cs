using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>PCG-XSH-RR 64/32 against the reference vectors of plan 05 (5.2); every vector starts from a new generator.</summary>
public class Pcg32Tests
{
    private static Pcg32 Reference() => new(42, 54);

    [Fact]
    public void NextUInt32_ReferenceSeed_ReproducesTheReferenceVector()
    {
        var rng = Reference();

        var values = Enumerable.Range(0, 6).Select(_ => rng.NextUInt32()).ToArray();

        values.ShouldBe([0xa15c02b7u, 0x7b47f409u, 0xba1d3330u, 0x83d2f293u, 0xbfa4784bu, 0xcbed606eu]);
    }

    [Fact]
    public void NextInt_ReferenceSeed_ReproducesTheReferenceVector()
    {
        var rng = Reference();

        var values = Enumerable.Range(0, 8).Select(_ => rng.NextInt(100)).ToArray();

        values.ShouldBe([83, 97, 24, 55, 55, 66, 85, 45]);
    }

    [Fact]
    public void NextDouble_ReferenceSeed_ReproducesTheReferenceVector()
    {
        var rng = Reference();
        double[] expected = [0.630310218644, 0.727008056007, 0.7486033648];

        var values = Enumerable.Range(0, 3).Select(_ => rng.NextDouble()).ToArray();

        for (var i = 0; i < expected.Length; i++)
        {
            values[i].ShouldBe(expected[i], 1e-12, $"value {i}");
        }
    }

    [Fact]
    public void NextNormal_ReferenceSeed_ReproducesTheReferenceVector()
    {
        var rng = Reference();
        double[] expected = [-0.138313665, -0.004184901, 0.146348752];

        var values = Enumerable.Range(0, 3).Select(_ => rng.NextNormal()).ToArray();

        for (var i = 0; i < expected.Length; i++)
        {
            values[i].ShouldBe(expected[i], 1e-9, $"value {i}");
        }
    }

    [Fact]
    public void SameSeedAndStream_GiveTheSameSequence()
    {
        var first = new Pcg32(7, 3);
        var second = new Pcg32(7, 3);

        var a = Enumerable.Range(0, 200).Select(_ => first.NextUInt32()).ToArray();
        var b = Enumerable.Range(0, 200).Select(_ => second.NextUInt32()).ToArray();

        a.ShouldBe(b);
    }

    [Fact]
    public void DifferentStreams_GiveDifferentSequences()
    {
        var demo = new Pcg32(42, 54);
        var small = new Pcg32(42, 55);

        var a = Enumerable.Range(0, 20).Select(_ => demo.NextUInt32()).ToArray();
        var b = Enumerable.Range(0, 20).Select(_ => small.NextUInt32()).ToArray();

        a.ShouldNotBe(b);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(100)]
    [InlineData(1_000_003)]
    [InlineData(int.MaxValue)]
    public void NextInt_StaysWithinTheBound(int bound)
    {
        var rng = new Pcg32(11, 5);

        for (var i = 0; i < 2000; i++)
        {
            rng.NextInt(bound).ShouldBeInRange(0, bound - 1);
        }
    }

    [Fact]
    public void NextInt_BoundOfOne_IsAlwaysZero()
    {
        var rng = Reference();

        Enumerable.Range(0, 50).Select(_ => rng.NextInt(1)).ShouldAllBe(value => value == 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void NextInt_NonPositiveBound_Throws(int bound)
        => Should.Throw<ArgumentOutOfRangeException>(() => Reference().NextInt(bound));

    [Fact]
    public void NextInt_SmallBound_HitsEveryValueRoughlyEvenly()
    {
        var rng = new Pcg32(1, 1);
        var counts = new int[6];

        for (var i = 0; i < 60_000; i++)
        {
            counts[rng.NextInt(6)]++;
        }

        counts.ShouldAllBe(count => count > 9_000 && count < 11_000);
    }

    [Fact]
    public void NextDouble_IsInTheHalfOpenUnitInterval()
    {
        var rng = Reference();

        for (var i = 0; i < 5000; i++)
        {
            rng.NextDouble().ShouldBeInRange(0.0, 1.0);
        }
    }

    [Fact]
    public void NextNormal_HasRoughlyZeroMeanAndUnitSpread()
    {
        var rng = new Pcg32(3, 9);
        var values = Enumerable.Range(0, 20_000).Select(_ => rng.NextNormal()).ToArray();

        var mean = values.Average();
        var variance = values.Sum(v => (v - mean) * (v - mean)) / values.Length;

        mean.ShouldBe(0.0, 0.05);
        variance.ShouldBe(1.0, 0.06);
    }

    [Fact]
    public void Shuffle_IsADeterministicPermutation()
    {
        var items = Enumerable.Range(0, 50).ToList();
        var again = Enumerable.Range(0, 50).ToList();

        new Pcg32(5, 5).Shuffle(items);
        new Pcg32(5, 5).Shuffle(again);

        items.ShouldBe(again);
        items.Order().ShouldBe(Enumerable.Range(0, 50));
        items.ShouldNotBe(Enumerable.Range(0, 50));
    }

    [Fact]
    public void Choose_FollowsTheWeightsAndNeverPicksAZeroWeight()
    {
        var rng = new Pcg32(8, 2);
        double[] weights = [1, 0, 3];
        var counts = new int[3];

        for (var i = 0; i < 20_000; i++)
        {
            counts[rng.Choose(weights)]++;
        }

        counts[1].ShouldBe(0);
        ((double)counts[2] / counts[0]).ShouldBe(3.0, 0.3);
    }

    [Fact]
    public void Choose_InvalidWeights_Throw()
    {
        var rng = Reference();

        Should.Throw<ArgumentException>(() => rng.Choose([]));
        Should.Throw<ArgumentException>(() => rng.Choose([0, 0]));
        Should.Throw<ArgumentException>(() => rng.Choose([1, -1]));
    }
}
