// A correct program: a nint or nuint widens to Int128 and UInt128 exactly (sign- or zero-extended), comes back through a
// checked conversion that fits at either width, and an unchecked (UInt128)n of a negative n is 2^128 + n.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3Int128NintOk
{
    public static nint RoundTrip(nint n)
    {
        Spec.Ensures<nint>(r => r == n, "The same value at either width.");
        Int128 wide = n;
        return checked((nint)wide);
    }

    public static UInt128 Unsigned(nuint n)
    {
        Spec.Ensures<UInt128>(r => r <= ulong.MaxValue && (nuint)r == n, "Zero-extended.");
        return n;
    }

    public static UInt128 Bits(nint n)
    {
        Spec.Requires(n < 0, "Negative.");
        Spec.Ensures<UInt128>(r => r > (UInt128)long.MaxValue * 2, "Sign-extended to 128 bits.");
        return unchecked((UInt128)n);
    }

    public static nint Small(Int128 x)
    {
        Spec.Requires(x >= int.MinValue && x <= int.MaxValue, "Fits int, so nint at either width.");
        Spec.Ensures<nint>(r => r == x, "The same value.");
        return checked((nint)x);
    }
}
