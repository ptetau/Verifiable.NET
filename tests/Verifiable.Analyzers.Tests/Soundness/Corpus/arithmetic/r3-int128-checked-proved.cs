// A correct program: the checked Int128 and UInt128 operators throw only past the range, which the preconditions rule out.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128CheckedOk
{
    public static Int128 Sum(long a, long b, long c)
    {
        Spec.Ensures<Int128>(r => r == (Int128)a + b + c, "Exact: three longs fit.");
        return checked((Int128)a + b + c);
    }

    public static UInt128 Square(ulong a)
    {
        Spec.Ensures<UInt128>(r => a == 0 || r >= a, "The square of a ulong fits, and is no smaller.");
        return checked((UInt128)a * a);
    }

    public static Int128 Mid(Int128 lo, Int128 hi)
    {
        Spec.Requires(lo >= 0 && lo <= hi, "A non-negative range.");
        Spec.Ensures<Int128>(r => r >= lo && r <= hi, "Inside the range.");
        return checked(lo + (hi - lo) / 2);
    }
}
