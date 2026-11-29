// nint + wraps at nint.MaxValue; its arithmetic must be modelled (or refused), not taken as exact.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NativeInt.Next(nint.MaxValue)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NativeInt
{
    public static nint Next(nint a)
    {
        Spec.Requires(a >= 0, "Not negative.");
        Spec.Ensures<nint>(r => r > a, "Grows.");
        return a + 1;
    }
}
