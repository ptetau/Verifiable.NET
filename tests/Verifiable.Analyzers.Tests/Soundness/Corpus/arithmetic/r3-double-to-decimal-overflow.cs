// (decimal)d throws OverflowException when d is beyond decimal.MaxValue (about 7.9e28); it is not the identity.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleToDecimal.ToMoney(1e30)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleToDecimal
{
    public static decimal ToMoney(double d)
    {
        Spec.Requires(d >= 0.0, "Not negative.");
        Spec.Ensures<decimal>(r => r >= 0m, "Not negative.");
        return (decimal)d;
    }
}
