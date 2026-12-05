// Math.Round(0.006, 2) is 0.01: rounding can raise a number, so "never above x" is wrong.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatRoundDigitsMovesUp.Cents(0.006)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatRoundDigitsMovesUp
{
    public static double Cents(double x)
    {
        Spec.Requires(x >= 0.0 && x < 1.0, "A fraction.");
        Spec.Ensures<double>(r => r <= x, "Never above.");
        return Math.Round(x, 2);
    }
}
