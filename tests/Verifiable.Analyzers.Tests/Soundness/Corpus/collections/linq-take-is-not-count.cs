// Take(n) gives at most the items there are, so its count is not always n.
// @expect: rejected
// @witness: Corpus.Collections.LinqTakeIsNotCount.Taken(5)
// @witness: Corpus.Collections.LinqTakeIsNotCount.Taken(-1)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqTakeIsNotCount
{
    public static int Taken(int n)
    {
        Spec.Ensures<int>(r => r == n, "Wrong: n items.");
        return ImmutableArray.Create(1, 2, 3).Take(n).Count();
    }
}
