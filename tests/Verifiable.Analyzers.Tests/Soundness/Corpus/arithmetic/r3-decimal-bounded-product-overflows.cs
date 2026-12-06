// Bounds let the model drop the overflow check on a product that always fits, but not on one that does not:
// 1e15m * 1e15m is 1e30, above decimal.MaxValue (about 7.9e28), and throws OverflowException (#228).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalBoundedOverflow.Area(1000000000000000m, 1000000000000000m)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalBoundedOverflow
{
    public static decimal Area(decimal w, decimal h)
    {
        Spec.Requires(w >= 0m && w <= 1_000_000_000_000_000m && h >= 0m && h <= 1_000_000_000_000_000m, "Bounded.");
        return w * h;
    }
}
