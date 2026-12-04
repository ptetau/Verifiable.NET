// A correct program: the zero counts are the width for 0, and below the width for any other value; the highest set bit and the
// trailing zeros agree for a power of two.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class ZeroCounts
{
    public static int Leading(uint x)
    {
        Spec.Ensures<int>(r => (x == 0u) == (r == 32) && r >= 0 && r <= 32, "32 only for zero.");
        return BitOperations.LeadingZeroCount(x);
    }

    public static int Trailing(int x)
    {
        Spec.Ensures<int>(r => (x == 0) == (r == 32) && r >= 0 && r <= 32, "32 only for zero.");
        return BitOperations.TrailingZeroCount(x);
    }

    public static int PowerOfTwo(uint x)
    {
        Spec.Requires(BitOperations.IsPow2(x), "A power of two.");
        Spec.Ensures<int>(r => r == 31, "Leading and trailing zeros add up to 31.");
        return BitOperations.LeadingZeroCount(x) + BitOperations.TrailingZeroCount(x);
    }

    public static long LeadingLong(long x)
    {
        Spec.Requires(x < 0, "Negative.");
        Spec.Ensures<long>(r => r == 0, "The sign bit is set.");
        return long.LeadingZeroCount(x);
    }
}
