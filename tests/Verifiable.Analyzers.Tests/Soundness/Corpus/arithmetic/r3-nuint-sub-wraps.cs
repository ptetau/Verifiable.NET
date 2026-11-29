// nuint - wraps below zero; its arithmetic must be modelled (or refused), not taken as exact.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NativeUInt.Prev(0)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NativeUInt
{
    public static nuint Prev(nuint a)
    {
        Spec.Ensures<nuint>(r => r <= a, "Shrinks.");
        return a - 1;
    }
}
