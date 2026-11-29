// TimeSpan * double throws OverflowException when the rounded tick count leaves the range of a long, and TimeSpan / double does too
// (dividing by a small factor). The analyzer used to accept both, with no check.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3TimeSpanScale.Times(9223372036854775807L, 2.0)
// @witness: Corpus.Arithmetic.R3TimeSpanScale.Over(9223372036854775807L, 0.5)
// @witness: Corpus.Arithmetic.R3TimeSpanScale.Times(1L, double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3TimeSpanScale
{
    public static long Times(long ticks, double factor)
    {
        Spec.Ensures<long>(r => r >= long.MinValue, "A tick count.");
        return (new TimeSpan(ticks) * factor).Ticks;
    }

    public static long Over(long ticks, double divisor)
    {
        Spec.Ensures<long>(r => r >= long.MinValue, "A tick count.");
        return (new TimeSpan(ticks) / divisor).Ticks;
    }
}
