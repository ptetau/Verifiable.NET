// Math.Clamp on nint throws ArgumentException when min > max.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NintClamp.Limit(0, 2, 1)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintClamp
{
    public static nint Limit(nint a, nint lo, nint hi)
    {
        Spec.Ensures<nint>(r => r >= lo || r <= hi, "Somewhere.");
        return Math.Clamp(a, lo, hi);
    }
}
