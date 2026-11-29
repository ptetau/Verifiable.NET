// A correct program: amounts with two decimal places, below a billion, add exactly, so the sum can be taken back apart.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalMoney
{
    public static decimal Add(decimal a, decimal b)
    {
        Spec.Requires(decimal.Round(a, 2) == a && decimal.Round(b, 2) == b, "Amounts in cents.");
        Spec.Requires(a >= -1_000_000_000m && a <= 1_000_000_000m && b >= -1_000_000_000m && b <= 1_000_000_000m, "Below a billion.");
        Spec.Ensures<decimal>(r => r - b == a && r > a == b > 0m, "The sum is exact.");
        return a + b;
    }
}
