// Spec.Sum adds left to right: 1e16 + 1 + 1 loses both ones (the spacing there is 2, ties go to even), while 1e16 + (1 + 1) does not.
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatSumNotAssociative.Total()
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatSumNotAssociative
{
    public static double Total()
    {
        Spec.Ensures<double>(r => r == 1e16 + (1.0 + 1.0), "Grouped from the right.");
        return Spec.Sum(0, 3, k => k == 0 ? 1e16 : 1.0);
    }
}
