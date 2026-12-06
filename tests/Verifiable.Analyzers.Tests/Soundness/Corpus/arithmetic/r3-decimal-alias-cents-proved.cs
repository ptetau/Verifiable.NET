// A correct program: Money's IsValid bounds it and puts it in cents, so sums are exact, two different amounts are at
// least a cent apart, and a rounded tax on Money is never more than the price (#228).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[TypeAlias<decimal>("A non-negative amount in cents up to a million.")]
public readonly partial record struct R3CentsMoney
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1_000_000m && decimal.Round(value, 2) == value;
}

[TypeAlias<decimal>("A rate between 0 and 1.")]
public readonly partial record struct R3CentsRate
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1m;
}

[Verifiable]
public static class R3DecimalAliasCents
{
    public static R3CentsMoney Add(R3CentsMoney a, R3CentsMoney b)
    {
        Spec.Requires(a + b <= 1_000_000m, "The sum fits.");
        Spec.Ensures<R3CentsMoney>(r => r - b == a, "Money adds exactly.");
        return new R3CentsMoney(a + b);
    }

    public static decimal Gap(R3CentsMoney a, R3CentsMoney b)
    {
        Spec.Requires(a < b, "Increasing.");
        Spec.Ensures<decimal>(r => r >= 0.01m && decimal.Round(r, 2) == r, "At least a cent apart.");
        return b - a;
    }

    public static decimal Gross(R3CentsMoney price, R3CentsRate rate)
    {
        Spec.Ensures<decimal>(r => r >= price && decimal.Round(r, 2) == r && r - price <= price, "A gross in cents.");
        var tax = decimal.Round(price * rate, 2);
        return price + tax;
    }
}
