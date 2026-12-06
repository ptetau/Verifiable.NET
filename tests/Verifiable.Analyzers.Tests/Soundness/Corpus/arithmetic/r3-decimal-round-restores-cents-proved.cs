// A correct program: the result of decimal.Round(x, 2) (and of Floor, Ceiling and Truncate) is on its grid, so sums of
// rounded cents stay in cents, and rounding a value already in cents again leaves it alone (#228).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalRoundRestores
{
    public static decimal Cart(decimal a, int qa, decimal b, int qb, decimal rate)
    {
        Spec.Requires(a >= 0m && a <= 1_000_000m && b >= 0m && b <= 1_000_000m, "Prices.");
        Spec.Requires(qa >= 0 && qa <= 1000 && qb >= 0 && qb <= 1000, "Quantities.");
        Spec.Requires(rate >= 0m && rate <= 1m, "A rate.");
        Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r && decimal.Round(r, 2, MidpointRounding.AwayFromZero) == r, "The total is in cents.");
        var sub = decimal.Round(a * qa, 2) + decimal.Round(b * qb, 2);
        var tax = decimal.Round(sub * rate, 2);
        return sub + tax;
    }

    public static decimal Below(decimal x)
    {
        Spec.Requires(x >= -1_000_000m && x <= 1_000_000m && decimal.Round(x, 2) == x, "An amount in cents.");
        Spec.Ensures<decimal>(r => decimal.Round(r, 0) == r && r > x - 1m && r <= x, "The whole amount below.");
        return decimal.Floor(x);
    }

    public static decimal Above(decimal x)
    {
        Spec.Requires(x >= -1_000_000m && x <= 1_000_000m, "Bounded.");
        Spec.Ensures<decimal>(r => decimal.Round(r, 0) == r && r >= x && decimal.Ceiling(r) == r && decimal.Truncate(r) == r, "A whole amount above.");
        return decimal.Ceiling(x);
    }
}
