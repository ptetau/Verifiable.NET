// Math.Sin of an infinity is NaN, so "Sin stays within [-1, 1]" fails there (every comparison with NaN is false).
// @expect: rejected
// @witness: Corpus.Calls.LibmSinOfInfinityIsNan.Wave(double.PositiveInfinity)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class LibmSinOfInfinityIsNan
{
    public static double Wave(double x)
    {
        Spec.Ensures<double>(r => r >= -1.0 && r <= 1.0, "Bounded.");
        return Math.Sin(x);
    }
}
