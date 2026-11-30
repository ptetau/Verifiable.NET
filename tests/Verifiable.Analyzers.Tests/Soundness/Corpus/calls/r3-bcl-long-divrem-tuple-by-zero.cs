// long.DivRem(a, 0) throws DivideByZeroException; the contract does not exclude zero.
// @expect: rejected
// @witness: Corpus.Calls.BclLongDivRemZero.Run(7L, 0L)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclLongDivRemZero
{
    public static long Run(long x, long y)
    {
        Spec.Requires(y > -5 && y < 5, "Small divisor.");
        Spec.Ensures<long>(r => r >= -5 || r < 5, "Trivially true.");
        var (_, rem) = long.DivRem(x, y);
        return rem;
    }
}
