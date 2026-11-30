// nint.MinValue / -1 throws OverflowException, even unchecked.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NintDiv.Quotient(nint.MinValue, -1)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3NintDiv
{
    public static nint Quotient(nint a, nint b)
    {
        Spec.Requires(b != 0, "No division by zero.");
        Spec.Ensures<nint>(r => r == a / b, "The quotient.");
        return a / b;
    }
}
