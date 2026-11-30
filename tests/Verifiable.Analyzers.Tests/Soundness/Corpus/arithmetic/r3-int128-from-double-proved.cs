// A correct program: (Int128)d truncates toward zero, NaN is 0 and a value out of range saturates; checked, a value in
// range converts.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128FromDoubleOk
{
    public static Int128 Saturate(double d)
    {
        Spec.Ensures<Int128>(r => !double.IsNaN(d) || r == 0, "NaN is zero.");
        Spec.Ensures<Int128>(r => !(d >= 1e39) || r == Int128.MaxValue, "Saturates at the top.");
        Spec.Ensures<Int128>(r => !(d <= -1e39) || r == Int128.MinValue, "Saturates at the bottom.");
        return (Int128)d;
    }

    public static UInt128 Unsigned(float f)
    {
        Spec.Ensures<UInt128>(r => !(f < 1f) || r == 0, "Below one is zero.");
        return (UInt128)f;
    }

    public static Int128 Checked(double d)
    {
        Spec.Requires(d > -1e30 && d < 1e30, "In range.");
        Spec.Ensures<Int128>(r => r > Int128.MinValue && r < Int128.MaxValue, "Far from the edges.");
        return checked((Int128)d);
    }
}
