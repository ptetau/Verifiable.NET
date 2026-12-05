// Math.Log(0) is -Infinity, so "the log of a non-negative number is finite" is wrong.
// @expect: rejected
// @witness: Corpus.Calls.LibmLogOfZeroNotFinite.Natural(0.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class LibmLogOfZeroNotFinite
{
    public static double Natural(double x)
    {
        Spec.Requires(x >= 0.0, "Not negative.");
        Spec.Ensures<double>(r => !double.IsInfinity(r), "Finite.");
        return Math.Log(x);
    }
}
