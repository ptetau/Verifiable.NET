// A promised rule (decision 0018): a line is price times quantity.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record PqLine(decimal Price, int Quantity, decimal Net)
{
    [Invariant("A line is price times quantity.")]
    public bool Multiplied => Price >= 0m && Price <= 1_000_000m && Net == Price * Quantity;
}

[Verifiable]
public static class PromisedPriceTimesQuantity
{
    public static PqLine Line(decimal price, int quantity)
    {
        Spec.Requires(price >= 0m && price <= 1_000_000m && decimal.Round(price, 2) == price, "A price in cents.");
        Spec.Requires(quantity >= 0 && quantity <= 1_000_000, "A quantity.");
        Spec.Ensures<PqLine>(r => r.Net == price * quantity, "Price times quantity.");
        return new PqLine(price, quantity, price * quantity);
    }
}
