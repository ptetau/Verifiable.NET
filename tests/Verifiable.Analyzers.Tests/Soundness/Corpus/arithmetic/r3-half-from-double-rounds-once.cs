// (Half)d rounds the double once: 1 + 2^-11 + 2^-41 is above the tie 1 + 2^-11, so it rounds up, while through float (which rounds it to the tie first) it goes to even, 1.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfFromDouble.SameAsThroughFloat(1.0004882812500004)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfFromDouble
{
    public static bool SameAsThroughFloat(double d)
    {
        Spec.Requires(d >= 1.0 && d <= 2.0, "In [1, 2].");
        Spec.Ensures<bool>(r => r, "Rounding through float changes nothing.");
        return (Half)d == (Half)(float)d;
    }
}
