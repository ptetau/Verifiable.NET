// WrapAdd's postcondition r == a + b is written under [UncheckedArithmetic], so a + b wraps there; read in the
// default-mode caller as exact arithmetic it would wrongly give r >= 0 for non-negative inputs.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UncheckedCalleeContract.Caller(int.MaxValue, 1)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UncheckedCalleeContract
{
    [UncheckedArithmetic]
    public static int WrapAdd(int a, int b)
    {
        Spec.Ensures<int>(r => r == a + b, "The wrapped sum.");
        return a + b;
    }

    public static int Caller(int a, int b)
    {
        Spec.Requires(a >= 0 && b >= 0, "Both are not negative.");
        Spec.Ensures<int>(r => r >= 0, "Not negative.");
        return WrapAdd(a, b);
    }
}
