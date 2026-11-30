// Math.Abs of a nint other than nint.MinValue is not negative, at both widths.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintAbsBounded
{
    public static nint Magnitude(nint a)
    {
        Spec.Requires(a > nint.MinValue, "Has a positive counterpart.");
        Spec.Ensures<nint>(r => r >= 0 && (r == a || r == -a), "The magnitude.");
        return Math.Abs(a);
    }
}
