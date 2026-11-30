// (UInt128)d saturates: every negative double, and NaN, becomes 0, so the result is not d's magnitude.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128FromDouble.Whole(-3.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128FromDouble
{
    public static UInt128 Whole(double d)
    {
        Spec.Requires(d <= -1.0 || d >= 1.0, "At least one in size.");
        Spec.Ensures<UInt128>(r => r >= 1, "Not zero.");
        return (UInt128)d;
    }
}
