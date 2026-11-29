// decimal.Remainder(a, 0) throws DivideByZeroException, as a % 0 does.
// @expect: rejected
// @witness: Corpus.Calls.BclDecimalRemainder.Rem(1m, 0m)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclDecimalRemainder
{
    public static decimal Rem(decimal a, decimal b)
    {
        Spec.Ensures<decimal>(r => true, "Returns.");
        return decimal.Remainder(a, b);
    }
}
