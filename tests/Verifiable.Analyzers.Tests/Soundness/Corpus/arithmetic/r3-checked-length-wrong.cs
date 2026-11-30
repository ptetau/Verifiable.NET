// Under [CheckedArithmetic] a one-item array's Length is 1, not 0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedLengthWrong.One(5)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedLengthWrong
{
    public static int One(int x)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: the array has one item.");
        return ImmutableArray.Create(x).Length;
    }
}
