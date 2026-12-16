namespace DeckSim;

/// <summary>
/// A small seeded generator (SplitMix64) for shuffles and the disruption schedule. It is not for security.
/// Its own algorithm, rather than <see cref="System.Random"/>, keeps a seed's trial identical across .NET versions.
/// </summary>
public sealed class SeededRng(ulong seed)
{
    private ulong state = seed;

    /// <summary>Two generators from one seed that do not share a sequence.</summary>
    public static SeededRng ForStream(int seed, ulong stream) =>
        new(unchecked(((ulong)(uint)seed << 32) ^ (stream * 0x9E3779B97F4A7C15UL)));

    public ulong NextUInt64()
    {
        unchecked
        {
            state += 0x9E3779B97F4A7C15UL;
            var z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>A uniform integer in [0, maxExclusive), without modulo bias.</summary>
    public int Next(int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxExclusive, 1);
        var bound = (ulong)maxExclusive;
        var limit = ulong.MaxValue - (ulong.MaxValue % bound);
        ulong value;
        do
        {
            value = NextUInt64();
        }
        while (value >= limit);

        return (int)(value % bound);
    }

    /// <summary>A uniform double in [0, 1).</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));
}
