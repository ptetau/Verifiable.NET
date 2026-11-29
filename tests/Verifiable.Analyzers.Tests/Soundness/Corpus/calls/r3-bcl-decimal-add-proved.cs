// A correct program: decimal.Add and friends are the operators + - * / %.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclDecimalAdd
{
    public static decimal Add(decimal a, decimal b)
    {
        Spec.Requires(a >= -1000m && a <= 1000m && b >= -1000m && b <= 1000m, "Small amounts.");
        Spec.Ensures<decimal>(r => r == a + b - a, "Adds then takes away.");
        return decimal.Subtract(decimal.Add(a, b), a);
    }
}
