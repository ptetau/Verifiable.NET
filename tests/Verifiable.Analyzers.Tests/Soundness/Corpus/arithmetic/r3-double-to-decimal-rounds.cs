// (decimal)d is not the exact value of d: 1e-20 as a double is 9.99999999999999945e-21, but (decimal)1e-20 is 1e-20m on
// every runtime (.NET 8-10 round to 15 significant digits, .NET 11 to decimal's precision; both land on 1e-20m).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleToDecimalRounds.ToMoney(1e-20)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleToDecimalRounds
{
    public static decimal ToMoney(double d)
    {
        Spec.Requires(d == 1e-20, "The double nearest 1e-20, which is just below it.");
        Spec.Ensures<decimal>(r => r < 0.00000000000000000001m, "The exact value, below 1e-20.");
        return (decimal)d;
    }
}
