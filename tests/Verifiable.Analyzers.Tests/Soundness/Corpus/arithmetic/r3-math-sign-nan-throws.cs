// Math.Sign(double.NaN) throws ArithmeticException; a double parameter can be NaN.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3SignNaN.Direction(double.NaN)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3SignNaN
{
    public static int Direction(double d)
    {
        Spec.Ensures<int>(r => r >= -1 && r <= 1, "A sign.");
        return Math.Sign(d);
    }
}
