// A correct program: CopySign, ScaleB, ILogB, MaxNumber, MinNumber, BitIncrement and BitDecrement are exact on every runtime, so these facts hold.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class ProvedFloatExactMembers
{
    public static double Negated(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r <= 0.0 && (r == x || r == -x), "The magnitude with a negative sign.");
        return Math.CopySign(x, -1.0);
    }

    public static double Doubled(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r == x + x, "Scaling by 2^1 is doubling.");
        return Math.ScaleB(x, 1);
    }

    public static int Exponent(double x)
    {
        Spec.Requires(x == 8.0, "Eight.");
        Spec.Ensures<int>(r => r == 3, "2^3.");
        return Math.ILogB(x);
    }

    public static double NumberWins(double x)
    {
        Spec.Requires(!double.IsNaN(x), "A number.");
        Spec.Ensures<double>(r => r == x, "A NaN loses to a number.");
        return double.MaxNumber(double.NaN, x);
    }

    public static double Up(double x)
    {
        Spec.Requires(!double.IsNaN(x) && !double.IsPositiveInfinity(x), "Room above.");
        Spec.Ensures<double>(r => r > x, "The next value up.");
        return Math.BitIncrement(x);
    }

    public static double Down(double x)
    {
        Spec.Requires(x == 0.0, "Zero.");
        Spec.Ensures<double>(r => r == -double.Epsilon, "The smallest negative subnormal.");
        return Math.BitDecrement(x);
    }
}
