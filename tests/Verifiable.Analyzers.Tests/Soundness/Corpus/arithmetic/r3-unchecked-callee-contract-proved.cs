// A correct program: WrapAdd's postcondition is read as wrapping arithmetic, which for small inputs is the exact sum.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3UncheckedCalleeSmall
{
    [UncheckedArithmetic]
    public static int WrapAdd(int a, int b)
    {
        Spec.Ensures<int>(r => r == a + b, "The wrapped sum.");
        return a + b;
    }

    public static int Caller(int a, int b)
    {
        Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "Small parts.");
        Spec.Ensures<int>(r => r >= 0 && r <= 2000, "A small sum.");
        return WrapAdd(a, b);
    }
}
