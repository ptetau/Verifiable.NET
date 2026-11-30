// A correct program: Int128 division truncates toward zero and the remainder takes the dividend's sign.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128DivisionOk
{
    public static Int128 Remainder(Int128 a, Int128 b)
    {
        Spec.Requires(b > 0, "A positive divisor.");
        Spec.Ensures<Int128>(r => r > -b && r < b && (r >= 0 || a < 0), "Smaller than the divisor, with the dividend's sign.");
        return a % b;
    }

    public static Int128 Half(Int128 a)
    {
        Spec.Ensures<Int128>(r => r * 2 <= a || a < 0, "Rounds toward zero.");
        return a / 2;
    }

    public static UInt128 Digits(UInt128 a)
    {
        Spec.Ensures<UInt128>(r => r < 10, "One digit.");
        return a % 10;
    }
}
