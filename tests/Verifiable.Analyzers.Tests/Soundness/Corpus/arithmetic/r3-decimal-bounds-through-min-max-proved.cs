// A correct program: bounds and the cent grid flow through Math.Min, Math.Max, Math.Clamp, Math.Abs and ?: (#228).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalBoundsFlow
{
    public static decimal Fee(decimal amount)
    {
        Spec.Requires(amount >= 0m && amount <= 1_000_000m, "An amount.");
        Spec.Ensures<decimal>(r => r >= 0.5m && r <= 10m && decimal.Round(r, 2) == r, "A fee in cents within the limits.");
        return Math.Clamp(decimal.Round(amount * 0.029m + 0.30m, 2), 0.5m, 10m);
    }

    public static decimal Discounted(decimal subtotal, decimal coupon)
    {
        Spec.Requires(subtotal >= 0m && subtotal <= 1_000_000m && decimal.Round(subtotal, 2) == subtotal, "A subtotal in cents.");
        Spec.Requires(coupon >= 0m && coupon <= 1_000m && decimal.Round(coupon, 2) == coupon, "A coupon in cents.");
        Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "Never below zero, in cents.");
        return subtotal - Math.Min(coupon, subtotal);
    }

    public static decimal Difference(decimal a, decimal b)
    {
        Spec.Requires(a >= -1_000_000m && a <= 1_000_000m && b >= -1_000_000m && b <= 1_000_000m, "Amounts.");
        Spec.Ensures<decimal>(r => r >= 0m && decimal.Round(r, 2) == r, "A distance in cents.");
        return Math.Abs(decimal.Round(a, 2) - decimal.Round(b, 2));
    }

    public static decimal Shipping(decimal subtotal, decimal rate)
    {
        Spec.Requires(subtotal >= 0m && subtotal <= 1_000_000m && rate >= 0m && rate <= 1m, "Inputs.");
        Spec.Ensures<decimal>(r => decimal.Round(r, 2) == r && r <= 1_000_050m, "A total in cents.");
        var shipping = subtotal >= 50m ? 0m : Math.Max(decimal.Round(subtotal * rate, 2), 4.99m);
        return decimal.Round(subtotal, 2) + shipping;
    }
}
