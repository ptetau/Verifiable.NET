// A spread that converts each item (int to long) is not modelled, so it is refused; the claim about it is also wrong.
// @expect: rejected
// @witness: Corpus.Collections.SpreadConvertedItems.Widen(System.Collections.Immutable.ImmutableList.Create(1))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpreadConvertedItems
{
    public static ImmutableList<long> Widen(ImmutableList<int> xs)
    {
        Spec.Ensures<ImmutableList<long>>(r => r.Count == 0, "Empty.");
        return [.. xs];
    }
}
