// -0.0 == 0.0, but 1.0 / -0.0 is -Infinity: a double that equals zero may be the negative zero.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NegativeZero.Inverse(-0.0)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NegativeZero
{
    public static double Inverse(double x)
    {
        Spec.Requires(x == 0.0, "Zero.");
        Spec.Ensures<double>(r => r > 0.0, "One over zero is +Infinity.");
        return 1.0 / x;
    }
}
