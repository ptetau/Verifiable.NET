// Under [CheckedArithmetic] n = 3 is not below the Count of a three-item list.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedCountVsIntWrong.Fits(3)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedCountVsIntWrong
{
    public static bool Fits(int n)
    {
        Spec.Requires(n <= 3, "At most three.");
        Spec.Ensures<bool>(r => r, "Wrong: n may equal the count.");
        var xs = ImmutableList.Create(10, 20, 30);
        return n < xs.Count;
    }
}
