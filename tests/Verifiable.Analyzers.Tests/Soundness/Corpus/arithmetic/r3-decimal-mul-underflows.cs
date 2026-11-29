// decimal keeps at most 28 decimal places, so a product below 1e-28 in size underflows to 0m.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalUnderflow.Product(0.00000000000000000001m, 0.00000000000000000001m)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalUnderflow
{
    public static decimal Product(decimal a, decimal b)
    {
        Spec.Requires(a > 0m && a < 1m && b > 0m && b < 1m, "Two positive fractions.");
        Spec.Ensures<decimal>(r => r > 0m, "A product of positives is positive.");
        return a * b;
    }
}
