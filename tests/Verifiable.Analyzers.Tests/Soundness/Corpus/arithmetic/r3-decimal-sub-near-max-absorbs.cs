// decimal - rounds too: MaxValue - 0.4m needs 30 significant digits and rounds back to MaxValue (#163).
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalSubAbsorb.Shrink(79228162514264337593543950335m, 0.4m)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DecimalSubAbsorb
{
    public static decimal Shrink(decimal a, decimal b)
    {
        Spec.Requires(a >= 0m && b > 0m && b <= 1m, "A difference that cannot overflow.");
        Spec.Ensures<decimal>(r => r < a, "Taking away a positive amount makes it smaller.");
        return a - b;
    }
}
