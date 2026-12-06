// A correct program: a rounded share of a total is within the total, a rounded net of a gross is within the gross,
// and monthly interest is below the balance. Each needs both the size of the exact quotient and how far rounding moves it (#228).
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalProRata
{
    public static decimal Share(decimal total, decimal weight, decimal totalWeight)
    {
        Spec.Requires(total >= 0m && total <= 1_000_000m && decimal.Round(total, 2) == total, "A total in cents.");
        Spec.Requires(totalWeight >= 1m && totalWeight <= 1000m && weight >= 0m && weight <= totalWeight, "Weights.");
        Spec.Ensures<decimal>(r => r >= 0m && r <= total && decimal.Round(r, 2) == r, "A share in cents.");
        return decimal.Round(total * weight / totalWeight, 2);
    }

    public static decimal Tax(decimal gross, decimal rate)
    {
        Spec.Requires(gross >= 0m && gross <= 1_000_000m && decimal.Round(gross, 2) == gross, "A gross in cents.");
        Spec.Requires(rate >= 0m && rate <= 1m, "A rate.");
        Spec.Ensures<decimal>(r => r >= 0m && r <= gross && decimal.Round(r, 2) == r, "Tax in cents.");
        var net = decimal.Round(gross / (1 + rate), 2);
        return gross - net;
    }

    public static decimal Interest(decimal balance, decimal annualRate)
    {
        Spec.Requires(balance >= 0m && balance <= 10_000_000m && annualRate >= 0m && annualRate <= 0.5m, "Inputs.");
        Spec.Ensures<decimal>(r => r >= 0m && r <= balance && decimal.Round(r, 2) == r, "Interest in cents.");
        return decimal.Round(balance * annualRate / 12m, 2);
    }
}
