// A correct program: (decimal)x is exact within decimal's range, and (Int128)m truncates toward zero.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128DecimalOk
{
    public static Int128 RoundTrip(long x)
    {
        Spec.Ensures<Int128>(r => r == x, "Exact.");
        return (Int128)(decimal)(Int128)x;
    }

    public static Int128 Truncate(decimal m)
    {
        Spec.Ensures<Int128>(r => (m >= 0m && r >= 0) || (m <= 0m && r <= 0), "Toward zero.");
        return (Int128)m;
    }

    public static UInt128 NearZero(decimal m)
    {
        Spec.Requires(m > -1m, "Above -1.");
        Spec.Ensures<UInt128>(r => m >= 1m || r == 0, "Below one is zero.");
        return (UInt128)m;
    }
}
