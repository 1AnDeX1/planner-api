namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>
/// PCG-XSH-RR 64/32 (O'Neill), written out here so that the demo data does not depend on the .NET version
/// (<see cref="Random"/> may change its algorithm between releases). The initialization is the reference one.
/// </summary>
public sealed class Pcg32
{
    private const ulong Multiplier = 6364136223846793005UL;
    private const double TwoPow53 = 9007199254740992.0;

    private readonly ulong _increment;
    private ulong _state;

    public Pcg32(ulong initState, ulong initSequence)
    {
        _state = 0;
        _increment = (initSequence << 1) | 1UL;
        NextUInt32();
        unchecked
        {
            _state += initState;
        }

        NextUInt32();
    }

    public uint NextUInt32()
    {
        unchecked
        {
            var old = _state;
            _state = (old * Multiplier) + _increment;

            var xorShifted = (uint)(((old >> 18) ^ old) >> 27);
            var rotation = (int)(old >> 59);
            return (xorShifted >> rotation) | (xorShifted << ((-rotation) & 31));
        }
    }

    /// <summary>A number in [0, 1) with 53 random bits, from two consecutive outputs.</summary>
    public double NextDouble()
    {
        var high = NextUInt32() >> 5;
        var low = NextUInt32() >> 6;
        return ((high * 67108864.0) + low) / TwoPow53;
    }

    /// <summary>A number in [0, <paramref name="bound"/>) without modulo bias: the outputs below <c>(2^32 - bound) % bound</c> are discarded.</summary>
    public int NextInt(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bound);

        var range = (uint)bound;
        var threshold = unchecked(0u - range) % range;
        while (true)
        {
            var value = NextUInt32();
            if (value >= threshold)
            {
                return (int)(value % range);
            }
        }
    }

    /// <summary>A standard normal number (Box-Muller, the cosine branch); uses two <see cref="NextDouble"/> and keeps nothing for the next call.</summary>
    public double NextNormal()
    {
        var first = NextDouble();
        var second = NextDouble();
        if (first == 0.0)
        {
            first = 1.0 / TwoPow53;
        }

        return Math.Sqrt(-2.0 * Math.Log(first)) * Math.Cos(2.0 * Math.PI * second);
    }

    /// <summary>The index of a weight picked with probability proportional to it; a zero weight is never picked.</summary>
    public int Choose(IReadOnlyList<double> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        if (weights.Count == 0 || weights.Any(weight => weight < 0 || double.IsNaN(weight)) || weights.Sum() <= 0)
        {
            throw new ArgumentException("Weights must be non-negative, with at least one positive.", nameof(weights));
        }

        var target = NextDouble() * weights.Sum();
        var cumulative = 0.0;
        var lastPositive = 0;
        for (var i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0)
            {
                continue;
            }

            cumulative += weights[i];
            lastPositive = i;
            if (target < cumulative)
            {
                return i;
            }
        }

        return lastPositive;
    }

    /// <summary>Fisher-Yates, from the end.</summary>
    public void Shuffle<T>(IList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
