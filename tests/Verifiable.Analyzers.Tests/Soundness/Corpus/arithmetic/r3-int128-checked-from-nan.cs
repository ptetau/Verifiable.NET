// checked((Int128)d) throws OverflowException for NaN (unchecked it is 0).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3Int128FromNaN.Whole(double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128FromNaN
{
    public static Int128 Whole(double d)
    {
        Spec.Requires(!(d >= 1e38) && !(d <= -1e38), "Small.");
        return checked((Int128)d);
    }
}
