// A decimal total built in a loop is the Spec.Sum of its decimal terms.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3SumDecimal
{
    public static decimal Payments(decimal amount, int months)
    {
        Spec.Requires(amount >= 0m && amount <= 1_000_000m && months >= 0 && months <= 600, "A bounded plan.");
        Spec.Ensures<decimal>(r => r == Spec.Sum(0, months, k => k % 12 == 11 ? amount + 1m : amount), "Each month's payment, plus a fee every twelfth month.");
        var total = 0m;
        for (var i = 0; i < months; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= months && total >= 0m && total <= 1_000_001m * i &&
                total == Spec.Sum(0, i, k => k % 12 == 11 ? amount + 1m : amount), "total is what was paid before month i.");
            Spec.Decreases(months - i, "i goes up.");
            total += i % 12 == 11 ? amount + 1m : amount;
        }
        return total;
    }
}
