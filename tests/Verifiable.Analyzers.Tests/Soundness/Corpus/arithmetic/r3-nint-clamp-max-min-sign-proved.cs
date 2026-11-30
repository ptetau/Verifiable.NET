// Math.Clamp, Max, Min and Sign on nint and nuint, with what they guarantee at both widths.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintClampMaxMinSign
{
    public static nint Limit(nint a, nint lo, nint hi)
    {
        Spec.Requires(lo <= hi, "A range.");
        Spec.Ensures<nint>(r => r >= lo && r <= hi, "Inside it.");
        return Math.Clamp(a, lo, hi);
    }

    public static nuint LimitU(nuint a, nuint lo, nuint hi)
    {
        Spec.Requires(lo <= hi, "A range.");
        Spec.Ensures<nuint>(r => r >= lo && r <= hi, "Inside it.");
        return Math.Clamp(a, lo, hi);
    }

    public static nint Larger(nint a, nint b)
    {
        Spec.Ensures<nint>(r => r >= a && r >= b && (r == a || r == b), "The larger.");
        return Math.Max(a, b);
    }

    public static nuint SmallerU(nuint a, nuint b)
    {
        Spec.Ensures<nuint>(r => r <= a && r <= b && (r == a || r == b), "The smaller.");
        return Math.Min(a, b);
    }

    public static int SignOf(nint a)
    {
        Spec.Ensures<int>(r => r == (a > 0 ? 1 : a < 0 ? -1 : 0), "The sign.");
        return Math.Sign(a);
    }
}
