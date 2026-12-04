// IndexOf finds the first equal item, not the last: with the item twice they differ.
// @expect: rejected
// @witness: Corpus.Collections.SeqIndexOfIsNotLast.Same(2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqIndexOfIsNotLast
{
    public static bool Same(int x)
    {
        Spec.Ensures<bool>(r => r, "Wrong: IndexOf and LastIndexOf agree.");
        var xs = ImmutableArray.Create(1, 2, 3, 2);
        return xs.IndexOf(x) == xs.LastIndexOf(x);
    }
}
