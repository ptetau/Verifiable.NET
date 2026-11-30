// With NaN, !(x < y) does not give x >= y: every comparison with NaN is false.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HalfTrichotomy.AtLeast((System.Half)float.NaN, (System.Half)1f)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HalfTrichotomy
{
    public static bool AtLeast(Half x, Half y)
    {
        Spec.Requires(!(x < y), "Not below.");
        Spec.Ensures<bool>(r => r, "So at least.");
        return x >= y;
    }
}
