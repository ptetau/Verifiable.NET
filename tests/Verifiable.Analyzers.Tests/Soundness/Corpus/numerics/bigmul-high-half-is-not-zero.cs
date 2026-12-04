// The high half of ulong.MaxValue * 2 is 1: the product does not fit in 64 bits.
// @expect: rejected
// @witness: Corpus.Numerics.BigMulHigh.Run(18446744073709551615UL, 2UL)
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class BigMulHigh
{
    public static ulong Run(ulong a, ulong b)
    {
        Spec.Requires(b <= 2UL, "Small factor.");
        Spec.Ensures<ulong>(r => r == 0UL, "Wrong: the product can need 65 bits.");
        return Math.BigMul(a, b, out var low);
    }
}
