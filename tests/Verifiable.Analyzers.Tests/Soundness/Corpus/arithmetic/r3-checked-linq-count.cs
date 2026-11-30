// Under [CheckedArithmetic] for x = 5 two of {x, 1, -1} are positive, not one.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedLinqCountWrong.Positives(5)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedLinqCountWrong
{
    public static int Positives(int x)
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: x may be positive too.");
        return ImmutableArray.Create(x, 1, -1).Count(v => v > 0);
    }
}
