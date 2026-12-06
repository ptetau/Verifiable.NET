// A correct program: with both factors at most a million (and the rate at most 2) the product is at most 2e12, far
// below decimal.MaxValue, so it never overflows and stays in range (#228).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalBoundedFits
{
    public static decimal Area(decimal w, decimal h, decimal rate)
    {
        Spec.Requires(w >= -1_000_000m && w <= 1_000_000m && h >= 0m && h <= 1_000_000m && rate >= 1m && rate <= 2m, "Bounded.");
        Spec.Ensures<decimal>(r => r >= -2_000_000_000_001m && r <= 2_000_000_000_001m, "Within two trillion.");
        return w * h * rate;
    }
}
