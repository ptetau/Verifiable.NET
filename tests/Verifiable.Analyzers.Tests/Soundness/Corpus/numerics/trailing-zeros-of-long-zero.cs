// ulong.TrailingZeroCount(0) is 64.
// @expect: rejected
// @witness: Corpus.Numerics.TrailingZerosOfLongZero.Run(0UL)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class TrailingZerosOfLongZero
{
    public static ulong Run(ulong x)
    {
        Spec.Ensures<ulong>(r => r <= 63UL, "Wrong: TrailingZeroCount(0) is 64.");
        return ulong.TrailingZeroCount(x);
    }
}
