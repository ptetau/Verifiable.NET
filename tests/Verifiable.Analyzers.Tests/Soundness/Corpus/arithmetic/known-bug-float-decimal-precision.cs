// Exact-Real modeling of double, float, and decimal ignores IEEE-754 rounding/precision loss and decimal underflow,
// allowing false proofs of mathematical identities that fail at runtime.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatDecimalPrecision.DoublePointOnePlusPointTwo()
// @witness: Corpus.Arithmetic.FloatDecimalPrecision.FloatPrecisionLoss()
// @witness: Corpus.Arithmetic.FloatDecimalPrecision.DecimalUnderflow()
// @known-bug: double, float, and decimal are modeled as exact SMT Real, so IEEE-754 rounding and decimal underflow are falsely proved (#143).
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatDecimalPrecision
{
    public static bool DoublePointOnePlusPointTwo()
    {
        Spec.Ensures<bool>(r => r == true, "0.1 + 0.2 == 0.3");
        return 0.1 + 0.2 == 0.3;
    }

    public static bool FloatPrecisionLoss()
    {
        Spec.Ensures<bool>(r => r == true, "16777216f + 1f > 16777216f");
        return (16777216f + 1f) > 16777216f;
    }

    public static bool DecimalUnderflow()
    {
        Spec.Ensures<bool>(r => r == true, "1e-20m * 1e-20m > 0m");
        return 0.00000000000000000001m * 0.00000000000000000001m > 0m;
    }
}
