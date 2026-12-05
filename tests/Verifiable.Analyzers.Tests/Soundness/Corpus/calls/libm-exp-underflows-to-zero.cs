// Math.Exp(-1000) underflows to 0 on every platform, so "Exp is positive" is wrong.
// @expect: rejected
// @witness: Corpus.Calls.LibmExpUnderflowsToZero.Growth(-1000.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class LibmExpUnderflowsToZero
{
    public static double Growth(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r > 0.0, "Always positive.");
        return Math.Exp(x);
    }
}
