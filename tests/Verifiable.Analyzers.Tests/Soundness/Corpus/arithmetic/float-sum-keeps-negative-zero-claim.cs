// The sum starts at +0.0, so a sum of one -0.0 is +0.0, not -0.0.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatSumKeepsNegativeZeroClaim.Total()
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatSumKeepsNegativeZeroClaim
{
    public static double Total()
    {
        Spec.Ensures<double>(r => double.IsNegative(r), "The sign of the only term.");
        return Spec.Sum(0, 1, k => -0.0);
    }
}
