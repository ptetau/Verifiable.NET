// A correct program: Exp, Log, Pow, Sin, Atan2, Hypot and Tanh are stated only by what every C library agrees on (C Annex F and the ranges), never by a computed value.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class ProvedLibmSpecialValues
{
    public static double Sigmoid(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r >= 0.0 && r <= 1.0, "A probability.");
        return 1.0 / (1.0 + Math.Exp(-x));
    }

    public static double LogOfOne(double x)
    {
        Spec.Requires(x == 1.0, "One.");
        Spec.Ensures<double>(r => r == 0.0, "ln 1.");
        return Math.Log(x);
    }

    public static double LogOfZero(double x)
    {
        Spec.Requires(x == 0.0, "Zero.");
        Spec.Ensures<double>(r => double.IsNegativeInfinity(r), "ln 0.");
        return Math.Log(x);
    }

    public static double PowZero(double x, double y)
    {
        Spec.Requires(y == 0.0, "No exponent.");
        Spec.Ensures<double>(r => r == 1.0, "Anything to the 0, NaN included.");
        return Math.Pow(x, y);
    }

    public static double Wave(double x)
    {
        Spec.Requires(!double.IsNaN(x) && !double.IsInfinity(x), "Finite.");
        Spec.Ensures<double>(r => r >= -2.0 && r <= 2.0, "Bounded.");
        return Math.Sin(x) + Math.Cos(x);
    }

    public static double Infinite(double x)
    {
        Spec.Requires(double.IsInfinity(x), "Infinite.");
        Spec.Ensures<double>(r => double.IsNaN(r), "Sin of an infinity.");
        return Math.Sin(x);
    }

    public static double Length(double x, double y)
    {
        Spec.Requires(double.IsPositiveInfinity(x) && double.IsNaN(y), "Infinity beats NaN.");
        Spec.Ensures<double>(r => double.IsPositiveInfinity(r), "Hypot with an infinity.");
        return double.Hypot(x, y);
    }

    public static double Saturated(double x)
    {
        Spec.Requires(double.IsPositiveInfinity(x), "Plus infinity.");
        Spec.Ensures<double>(r => r == 1.0, "tanh at infinity.");
        return Math.Tanh(x);
    }
}
