// Max of an empty sequence of ints throws InvalidOperationException (it does not return 0).
// @expect: rejected
// @witness: Corpus.Collections.LinqMaxEmpty.Greatest(0)
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqMaxEmpty
{
    public static int Greatest(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "A short list.");
        Spec.Ensures<int>(r => r >= 0, "Wrong: the greatest is not negative.");
        return ImmutableList.Create(1, 2, 3).Take(n).Max();
    }
}
