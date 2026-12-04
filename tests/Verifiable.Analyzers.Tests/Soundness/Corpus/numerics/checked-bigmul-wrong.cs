// Under [CheckedArithmetic] (long is a bit-vector) the high half of long.MinValue squared is 2^62, so a claim of 0 is wrong.
// @expect: rejected
// @witness: Corpus.Numerics.CheckedBigMulWrong.Run(-9223372036854775808L)
using System;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
[CheckedArithmetic]
public static class CheckedBigMulWrong
{
    public static long Run(long a)
    {
        Spec.Ensures<long>(r => r == 0L, "Wrong: long.MinValue squared is 2^126, so the high half is 2^62.");
        return Math.BigMul(a, a, out var low);
    }
}
