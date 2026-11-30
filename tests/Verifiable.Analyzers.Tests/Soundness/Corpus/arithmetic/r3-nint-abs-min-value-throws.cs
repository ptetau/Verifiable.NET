// Math.Abs(nint.MinValue) throws OverflowException, at either width.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NintAbs.Magnitude(nint.MinValue)
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintAbs
{
    public static nint Magnitude(nint a)
    {
        Spec.Ensures<nint>(r => r >= 0, "Not negative.");
        return Math.Abs(a);
    }
}
