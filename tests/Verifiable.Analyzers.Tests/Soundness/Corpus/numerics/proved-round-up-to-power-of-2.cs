// A correct program: for 1..2^31 the result is the least power of two at or above the value.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class RoundUpFacts
{
    public static uint InRange(uint x)
    {
        Spec.Requires(x >= 1u && x <= 0x80000000u, "Up to the largest power of two.");
        Spec.Ensures<uint>(r => r >= x && BitOperations.IsPow2(r) && (r == 1u || (r >> 1) < x), "The least power of two not below x.");
        return BitOperations.RoundUpToPowerOf2(x);
    }

    public static uint OfZero(uint x)
    {
        Spec.Requires(x == 0u, "Zero.");
        Spec.Ensures<uint>(r => r == 0u, "0 rounds to 0.");
        return BitOperations.RoundUpToPowerOf2(x);
    }

    public static uint Wraps(uint x)
    {
        Spec.Requires(x > 0x80000000u, "Above the largest power of two of the width.");
        Spec.Ensures<uint>(r => r == 0u, "It wraps to 0.");
        return BitOperations.RoundUpToPowerOf2(x);
    }
}
