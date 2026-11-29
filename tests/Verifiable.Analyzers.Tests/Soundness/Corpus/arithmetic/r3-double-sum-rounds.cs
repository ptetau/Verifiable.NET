// 0.1 + 0.2 is 0.30000000000000004 in double, not 0.3: each double operation rounds, also when the operands are not constants.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleSum.SumIsExact(0.1, 0.2)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleSum
{
    public static bool SumIsExact(double a, double b)
    {
        Spec.Requires(a == 0.1 && b == 0.2, "A tenth and a fifth.");
        Spec.Ensures<bool>(r => r == true, "They add up to 0.3.");
        return a + b == 0.3;
    }
}
