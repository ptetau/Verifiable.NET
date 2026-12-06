// A value already in cents is its own decimal.Round(x, 2), but not its own decimal.Round(x, 1):
// 0.05m rounds half to even, to 0.0m (#228).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalRoundCoarser.Tenths(0.05m)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalRoundCoarser
{
    public static decimal Tenths(decimal x)
    {
        Spec.Requires(x >= 0m && x <= 1_000_000m && decimal.Round(x, 2) == x, "An amount in cents.");
        Spec.Ensures<decimal>(r => r == x, "Rounding to tenths leaves cents alone.");
        return decimal.Round(x, 1);
    }
}
