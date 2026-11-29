// decimal holds 28-29 significant digits: 10000000000m + 0.0000000000000000000000000001m needs 39, and rounds back to 10000000000m.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalAbsorb.Grow(10000000000m, 0.0000000000000000000000000001m)
// @known-bug: decimal + and - are modeled as exact; only * and / round (#143 fixed the underflow of * and the rounding of /).
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalAbsorb
{
    public static decimal Grow(decimal a, decimal b)
    {
        Spec.Requires(a >= 1m && a <= 1000000000000m && b > 0m && b <= 1m, "A sum that cannot overflow.");
        Spec.Ensures<decimal>(r => r > a, "Adding a positive amount makes it bigger.");
        return a + b;
    }
}
