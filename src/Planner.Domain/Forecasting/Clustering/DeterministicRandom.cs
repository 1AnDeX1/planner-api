namespace Planner.Domain.Forecasting.Clustering;

/// <summary>
/// SplitMix64: a small, fully specified generator, so that the same seed gives the same numbers on every platform and in every version
/// of the runtime (<see cref="System.Random"/> promises neither). The only source of randomness of the forecast; it holds its own state and
/// is not shared between threads.
/// </summary>
public sealed class DeterministicRandom
{
    private ulong _state;

    public DeterministicRandom(ulong seed)
    {
        _state = seed;
    }

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>A number in [0, 1) with 53 random bits.</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);

    /// <summary>A number in [0, <paramref name="bound"/>); the bias of the remainder is below 2⁻³² for any realistic bound.</summary>
    public int NextInt(int bound)
    {
        if (bound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bound), "The bound must be positive.");
        }

        return (int)(NextUInt64() % (ulong)bound);
    }

    /// <summary>A seed derived from a base seed, a name (an issue type) and a number, so that every use of randomness is independent and does not depend on the order of the work.</summary>
    public static ulong Derive(ulong seed, string name, int salt)
    {
        // FNV-1a over the UTF-8 bytes: stable on every platform.
        var hash = 14695981039346656037UL;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(name))
        {
            hash = unchecked((hash ^ b) * 1099511628211UL);
        }

        return unchecked(seed ^ hash ^ ((ulong)(uint)salt * 0x9E3779B97F4A7C15UL));
    }
}
