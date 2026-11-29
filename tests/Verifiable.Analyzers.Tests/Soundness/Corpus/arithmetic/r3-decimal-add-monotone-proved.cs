// A correct program: decimal + rounds, but never below an operand when the other is not negative (rounding is monotone).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalMonotone
{
    public static decimal Grow(decimal a, decimal b)
    {
        Spec.Requires(a >= 0m && a <= 1000000m && b >= 0m && b <= 1000000m, "Two small amounts.");
        Spec.Ensures<decimal>(r => r >= a && r >= b, "The sum is at least each amount.");
        return a + b;
    }

    public static decimal Scale(decimal price, int quantity)
    {
        Spec.Requires(price >= 0m && price <= 1000000m && quantity >= 1 && quantity <= 1000, "A price and a count.");
        Spec.Ensures<decimal>(r => r >= price, "A line costs at least one unit.");
        return price * quantity;
    }
}
