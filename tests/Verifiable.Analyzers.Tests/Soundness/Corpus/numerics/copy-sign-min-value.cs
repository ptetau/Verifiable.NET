// CopySign(int.MinValue, 1) has no positive counterpart and throws OverflowException.
// @expect: rejected
// @witness: Corpus.Numerics.CopySignMin.Run(-2147483648, 1)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class CopySignMin
{
    public static int Run(int value, int sign)
    {
        Spec.Ensures<int>(r => r == r, "Fine, if it returned.");
        return int.CopySign(value, sign);
    }
}
