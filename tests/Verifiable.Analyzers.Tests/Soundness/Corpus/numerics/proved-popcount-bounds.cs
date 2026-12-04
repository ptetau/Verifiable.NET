// A correct program: the population count of a 32-bit value is 0..32, and a negative int has its sign bit set.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class PopCountBounds
{
    public static int OfUInt(uint x)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 32, "A count of bits.");
        return BitOperations.PopCount(x);
    }

    public static int OfNegativeInt(int x)
    {
        Spec.Requires(x < 0, "Negative.");
        Spec.Ensures<int>(r => r >= 1 && r <= 32, "The sign bit is set.");
        return int.PopCount(x);
    }

    public static ulong OfULong(ulong x)
    {
        Spec.Ensures<ulong>(r => r <= 64UL, "A count of bits.");
        return ulong.PopCount(x);
    }
}
