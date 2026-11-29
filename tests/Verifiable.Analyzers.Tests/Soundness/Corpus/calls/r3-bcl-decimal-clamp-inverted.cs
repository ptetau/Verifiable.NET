// decimal.Clamp(v, min, max) throws ArgumentException when min > max.
// @expect: rejected
// @witness: Corpus.Calls.BclDecimalClamp.Clamp(5m, 10m, 0m)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclDecimalClamp
{
    public static decimal Clamp(decimal v, decimal lo, decimal hi)
    {
        Spec.Ensures<decimal>(r => true, "Returns.");
        return decimal.Clamp(v, lo, hi);
    }
}
