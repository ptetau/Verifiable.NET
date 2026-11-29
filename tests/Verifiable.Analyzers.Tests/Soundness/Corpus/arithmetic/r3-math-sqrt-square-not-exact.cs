// Math.Sqrt rounds: Math.Sqrt(2.0) squared is 2.0000000000000004.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3SqrtSquare.Root(2.0)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3SqrtSquare
{
    public static double Root(double x)
    {
        Spec.Requires(x >= 0.0 && x <= 100.0, "Small and not negative.");
        Spec.Ensures<double>(r => r * r == x, "The square of the root is the number.");
        return Math.Sqrt(x);
    }
}
