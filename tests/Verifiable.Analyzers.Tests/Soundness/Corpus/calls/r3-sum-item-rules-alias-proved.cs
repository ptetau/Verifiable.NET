// A decimal total of TypeAlias items: each amount is at most 1000, so the total of any list fits in decimal (#124).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[TypeAlias<decimal>("An amount is from 0 to 1000.")]
public readonly partial record struct R3SumAmount
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1000m;
}

[Verifiable]
public sealed record R3SumBasket(ImmutableArray<R3SumAmount> Amounts)
{
    [Invariant("The total is never negative.")]
    public bool TotalNotNegative => Amounts.IsDefault || Spec.Sum(0, Amounts.Length, i => Amounts[i].Value) >= 0m;
}

[Verifiable]
public static class R3SumItemRules
{
    public static decimal Total(ImmutableArray<R3SumAmount> amounts)
    {
        Spec.Requires(!amounts.IsDefault, "A real list.");
        Spec.Ensures<decimal>(r => r == Spec.Sum(0, amounts.Length, i => amounts[i].Value), "The total of the amounts.");
        return Spec.Sum(0, amounts.Length, i => amounts[i].Value);
    }

    public static decimal BasketTotal(R3SumBasket basket)
    {
        Spec.Requires(basket is not null && !basket.Amounts.IsDefault, "A basket.");
        return Spec.Sum(0, basket.Amounts.Length, i => basket.Amounts[i].Value);
    }
}
