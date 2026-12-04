// Under [CheckedArithmetic] int.PopCount of a value and of its complement is 32, not 31.
// @expect: rejected
// @witness: Corpus.Numerics.CheckedPopCountWrong.Run(5)
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
[CheckedArithmetic]
public static class CheckedPopCountWrong
{
    public static int Run(int x)
    {
        Spec.Ensures<int>(r => r == 31, "Wrong: a bit is in the value or in its complement, so 32.");
        return int.PopCount(x) + int.PopCount(~x);
    }
}
