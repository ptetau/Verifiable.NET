// nint.MaxValue is a property, not a constant: it is long.MaxValue only in a 64-bit process.
// @expect: rejected
// @no-witness: wrong only in a 32-bit process, where nint.MaxValue is int.MaxValue; the corpus runs 64-bit
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintMaxValue
{
    public static nint Top()
    {
        Spec.Ensures<nint>(r => r == long.MaxValue, "The 64-bit maximum.");
        return nint.MaxValue;
    }
}
