// `double.NaN == double.NaN` is false in C#, and `NaN < 0 || NaN >= 0` is false, but SMT models `double` as Real where both are always true.
// @expect: rejected
// @witness: Corpus.Arithmetic.DoubleNanReflexive.IsSelfEqual(double.NaN)
// @witness: Corpus.Arithmetic.DoubleNanReflexive.IsTrichotomy(double.NaN)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class DoubleNanReflexive
{
    public static bool IsSelfEqual(double x)
    {
        Spec.Ensures<bool>(r => r == true, "Always equal to itself.");
        return x == x;
    }

    public static bool IsTrichotomy(double x)
    {
        Spec.Ensures<bool>(r => r == true, "Always < 0 or >= 0.");
        return x < 0 || x >= 0;
    }
}
