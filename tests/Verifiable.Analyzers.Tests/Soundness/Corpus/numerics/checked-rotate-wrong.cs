// Under [CheckedArithmetic] rotating an int left by 1 moves the sign bit to bit 0: int.MinValue becomes 1, not 0.
// @expect: rejected
// @witness: Corpus.Numerics.CheckedRotateWrong.Run(-2147483648)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
[CheckedArithmetic]
public static class CheckedRotateWrong
{
    public static int Run(int x)
    {
        Spec.Ensures<int>(r => r == x << 1, "Wrong: the shifted-out bit comes back.");
        return int.RotateLeft(x, 1);
    }
}
