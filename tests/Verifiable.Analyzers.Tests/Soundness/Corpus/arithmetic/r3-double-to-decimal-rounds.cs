// (decimal)d keeps 15 significant digits: (decimal)(1.0 / 3.0) is 0.333333333333333m, below 0.3333333333333333m.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleToDecimalRounds.ToMoney(1.0 / 3.0)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleToDecimalRounds
{
    public static decimal ToMoney(double d)
    {
        Spec.Requires(d == 1.0 / 3.0, "The double nearest a third.");
        Spec.Ensures<decimal>(r => r > 0.3333333333333333m, "Its exact value is above 0.3333333333333333.");
        return (decimal)d;
    }
}
