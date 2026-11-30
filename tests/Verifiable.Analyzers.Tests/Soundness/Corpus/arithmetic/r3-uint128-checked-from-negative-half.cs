// checked((UInt128)d) throws OverflowException for every negative double, -0.5 included, although it truncates to 0
// (checked((ulong)-0.5) does not throw); -0.0 does not throw.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128CheckedHalf.Whole(-0.5)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128CheckedHalf
{
    public static UInt128 Whole(double d)
    {
        Spec.Requires(d > -1.0 && d < 1e30, "Truncates to a value of the type.");
        return checked((UInt128)d);
    }
}
