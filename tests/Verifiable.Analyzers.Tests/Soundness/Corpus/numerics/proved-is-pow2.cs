// A correct program: IsPow2 is true for a positive value with one bit set, and false for int.MinValue and for 0.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class IsPow2Facts
{
    public static bool OfInt(int x)
    {
        Spec.Ensures<bool>(r => r == (x > 0 && (x & (x - 1)) == 0), "A positive value with one bit set.");
        return int.IsPow2(x);
    }

    public static bool OfUInt(uint x)
    {
        Spec.Ensures<bool>(r => r == (x != 0u && (x & (x - 1u)) == 0u), "A nonzero value with one bit set.");
        return BitOperations.IsPow2(x);
    }

    public static bool OfULong(ulong x)
    {
        Spec.Requires(x == 1UL << 40, "A power of two.");
        Spec.Ensures<bool>(r => r, "True.");
        return ulong.IsPow2(x);
    }
}
