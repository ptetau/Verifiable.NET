// CopySign(5, -1) is -5: the result is not always non-negative.
// @expect: rejected
// @witness: Corpus.Numerics.CopySignNegative.Run(5, -1)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class CopySignNegative
{
    public static int Run(int value, int sign)
    {
        Spec.Requires(value > 0, "Positive.");
        Spec.Ensures<int>(r => r > 0, "Wrong: a negative sign makes it negative.");
        return int.CopySign(value, sign);
    }
}
