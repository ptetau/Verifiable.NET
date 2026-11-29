// An order total: each line's amount is its quantity times its unit price by the line's invariant, and both are
// bounded by their aliases, so the sum of the line amounts fits in decimal (#124).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[TypeAlias<int>("A quantity is from 1 to 100.")]
public readonly partial record struct R3SumQuantity
{
    public static bool IsValid(int value) => value >= 1 && value <= 100;
}

[TypeAlias<decimal>("A unit price is from 0 to 10000.")]
public readonly partial record struct R3SumUnitPrice
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 10_000m;
}

[Verifiable]
public sealed record R3SumLine(R3SumQuantity Quantity, R3SumUnitPrice UnitPrice, decimal Amount)
{
    [Invariant("The amount is the quantity times the unit price.")]
    public bool AmountIsQuantityTimesPrice => Amount == Quantity.Value * UnitPrice.Value;
}

[Verifiable]
public sealed record R3SumOrder(ImmutableArray<R3SumLine> Lines)
{
    [Invariant("The total is never negative.")]
    public bool TotalNotNegative => Lines.IsDefault || Spec.Sum(0, Lines.Length, i => Lines[i].Amount) >= 0m;
}

[Verifiable]
public static class R3SumOrders
{
    public static decimal Total(R3SumOrder order)
    {
        Spec.Requires(order is not null && !order.Lines.IsDefault, "An order.");
        return Spec.Sum(0, order.Lines.Length, i => order.Lines[i].Amount);
    }
}
