// long.DivRem(long.MinValue, -1) throws OverflowException; the remainder alone would have been 0.
// @expect: rejected
// @witness: Corpus.Calls.BclLongDivRemMinusOne.Run(long.MinValue, -1L)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclLongDivRemMinusOne
{
    public static long Run(long x, long y)
    {
        Spec.Requires(y != 0, "No division by zero.");
        Spec.Ensures<long>(r => r == x % y, "The remainder.");
        var (_, rem) = long.DivRem(x, y);
        return rem;
    }
}
