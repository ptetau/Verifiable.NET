// Excluding long.MinValue rules out the only nint Math.Abs throws on in a 64-bit process, not int.MinValue in a 32-bit one.
// @expect: rejected
// @no-witness: wrong only in a 32-bit process, where Math.Abs((nint)int.MinValue) throws; the corpus runs 64-bit
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintAbsLong
{
    public static nint Magnitude(nint a)
    {
        Spec.Requires(a > long.MinValue, "Not the 64-bit minimum.");
        Spec.Ensures<nint>(r => r >= 0, "Not negative.");
        return Math.Abs(a);
    }
}
