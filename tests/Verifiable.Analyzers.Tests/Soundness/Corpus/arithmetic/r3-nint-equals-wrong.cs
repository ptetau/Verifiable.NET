// nint.Equals is true for equal values, so "never equal" is wrong.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NintEqualsWrong.Same(3, 3)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintEqualsWrong
{
    public static bool Same(nint a, nint b)
    {
        Spec.Ensures<bool>(r => !r, "Never equal.");
        return a.Equals(b);
    }
}
