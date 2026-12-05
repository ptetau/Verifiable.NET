// Slice(1, 2)[0] is item 1 of the array, not item 0.
// @expect: rejected
// @witness: Corpus.Collections.SpanSliceWrongItem.First(System.Collections.Immutable.ImmutableArray.Create(1, 2, 3))
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpanSliceWrongItem
{
    public static int First(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length >= 3, "Three items.");
        Spec.Ensures<int>(r => r == a[0], "Wrong: the slice starts at 1.");
        return a.AsSpan().Slice(1, 2)[0];
    }
}
