// checked(-x) on UInt128 throws OverflowException for every x but 0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UInt128Negate.Negate((System.UInt128)1)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UInt128Negate
{
    public static UInt128 Negate(UInt128 x)
    {
        Spec.Requires(x <= 1, "Zero or one.");
        return checked(-x);
    }
}
