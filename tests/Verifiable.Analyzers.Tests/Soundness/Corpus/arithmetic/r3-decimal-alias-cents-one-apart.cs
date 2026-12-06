// Two different amounts in cents differ by at least a cent, not two: 0.00 and 0.01 are valid Money (#228).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalGap.Gap(new Corpus.Arithmetic.R3GapMoney(0m), new Corpus.Arithmetic.R3GapMoney(0.01m))
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[TypeAlias<decimal>("A non-negative amount in cents up to a million.")]
public readonly partial record struct R3GapMoney
{
    public static bool IsValid(decimal value) => value >= 0m && value <= 1_000_000m && decimal.Round(value, 2) == value;
}

[Verifiable]
public static class R3DecimalGap
{
    public static decimal Gap(R3GapMoney a, R3GapMoney b)
    {
        Spec.Requires(a < b, "Increasing.");
        Spec.Ensures<decimal>(r => r >= 0.02m, "At least two cents apart.");
        return b - a;
    }
}
