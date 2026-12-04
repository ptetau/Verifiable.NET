// A correct program: CopySign takes the sign of its second argument (zero counts as positive) and the magnitude of the first.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class CopySignFacts
{
    public static int Of(int value, int sign)
    {
        Spec.Requires(value != int.MinValue, "No positive counterpart for int.MinValue.");
        Spec.Ensures<int>(r => (sign < 0 ? r <= 0 : r >= 0) && (r == value || r == -value), "The magnitude of value, the sign of sign.");
        return int.CopySign(value, sign);
    }

    public static int NegativeSignKeepsMinValue(int sign)
    {
        Spec.Requires(sign < 0, "Negative sign.");
        Spec.Ensures<int>(r => r == int.MinValue, "-abs(MinValue) is MinValue.");
        return int.CopySign(int.MinValue, sign);
    }

    public static long LongOf(long value)
    {
        Spec.Requires(value != long.MinValue, "No positive counterpart.");
        Spec.Ensures<long>(r => r >= 0, "Zero is positive.");
        return long.CopySign(value, 0L);
    }
}
