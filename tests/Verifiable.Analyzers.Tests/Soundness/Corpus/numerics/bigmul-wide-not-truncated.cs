// The 128-bit BigMul result is not truncated to 64 bits: ulong.MaxValue * ulong.MaxValue is far above ulong.MaxValue.
// @expect: rejected
// @witness: Corpus.Numerics.BigMulWideWrong.Run(18446744073709551615UL)
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class BigMulWideWrong
{
    public static UInt128 Run(ulong a)
    {
        Spec.Ensures<UInt128>(r => r <= ulong.MaxValue, "Wrong: the product can need 128 bits.");
        return Math.BigMul(a, a);
    }
}
