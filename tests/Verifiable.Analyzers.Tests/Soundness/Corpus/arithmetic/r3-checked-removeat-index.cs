// Under [CheckedArithmetic] RemoveAt(3) on a three-item list throws ArgumentOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedRemoveAtIndexWrong.Remove(3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedRemoveAtIndexWrong
{
    public static int Remove(int i)
    {
        Spec.Requires(i >= 0 && i <= 3, "Wrong: 3 is out of range for RemoveAt.");
        return ImmutableList.Create(1, 2, 3).RemoveAt(i).Count;
    }
}
