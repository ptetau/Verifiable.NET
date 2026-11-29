// 1m / 3m is 0.3333333333333333333333333333m (rounded to 28 places), and times 3m that is 0.9999999999999999999999999999m.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalDivision.Third(1m)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalDivision
{
    public static decimal Third(decimal x)
    {
        Spec.Requires(x == 1m, "One.");
        Spec.Ensures<decimal>(r => r * 3m == 1m, "A third, times three, is one.");
        return x / 3m;
    }
}
