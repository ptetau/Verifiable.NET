// A correct program: Round(x, digits) is stated only up to what every .NET version agrees on: a bound on the distance, the sign, NaN and zero.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class ProvedFloatRoundDigitsBounded
{
    public static double Cents(double x)
    {
        Spec.Requires(x >= -1000000.0 && x <= 1000000.0, "An amount.");
        Spec.Ensures<double>(r => r - x <= 0.0051 && x - r <= 0.0051, "Within a cent.");
        return Math.Round(x, 2);
    }

    public static double Whole(double x)
    {
        Spec.Ensures<double>(r => r == Math.Round(x) || double.IsNaN(x), "No digits is Round(x).");
        return Math.Round(x, 0);
    }

    public static double Zero(double x)
    {
        Spec.Requires(x == 0.0, "Zero.");
        Spec.Ensures<double>(r => r == 0.0, "Zero stays.");
        return Math.Round(x, 3);
    }
}
