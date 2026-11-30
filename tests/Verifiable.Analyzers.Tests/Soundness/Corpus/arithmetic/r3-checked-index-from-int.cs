// Under [CheckedArithmetic] i = 3 is one past the end of a three-item array: the indexer throws.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedIndexFromIntWrong.At(3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedIndexFromIntWrong
{
    public static int At(int i)
    {
        Spec.Requires(i >= 0 && i <= 3, "Wrong: 3 is out of range.");
        var xs = ImmutableArray.Create(10, 20, 30);
        return xs[i];
    }
}
