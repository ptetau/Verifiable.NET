// !(d >= 100.0) && !(d <= -100.0) holds for NaN, and checked((int)NaN) throws OverflowException.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedNanCast.ToInt(double.NaN)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3CheckedNanCast
{
    public static int ToInt(double d)
    {
        Spec.Requires(!(d >= 100.0) && !(d <= -100.0), "Not outside -100..100.");
        return checked((int)d);
    }
}
