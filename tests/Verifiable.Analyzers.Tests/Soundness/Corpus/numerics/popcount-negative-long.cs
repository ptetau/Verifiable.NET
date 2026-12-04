// long.PopCount counts the bits of the two's-complement pattern, so a negative value has at least one (long.MinValue exactly one).
// @expect: rejected
// @witness: Corpus.Numerics.PopCountNegative.Run(-1L)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class PopCountNegative
{
    public static long Run(long x)
    {
        Spec.Requires(x < 0, "Negative.");
        Spec.Ensures<long>(r => r <= 62, "Wrong: -1 has 64 bits set.");
        return long.PopCount(x);
    }
}
