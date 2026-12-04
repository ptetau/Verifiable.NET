// For long operands the high half is signed: -1 * 1 has the high half -1.
// @expect: rejected
// @witness: Corpus.Numerics.BigMulSigned.Run(-1L, 1L)
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class BigMulSigned
{
    public static long Run(long a, long b)
    {
        Spec.Ensures<long>(r => r >= 0, "Wrong: a negative product has a negative high half.");
        return Math.BigMul(a, b, out var low);
    }
}
