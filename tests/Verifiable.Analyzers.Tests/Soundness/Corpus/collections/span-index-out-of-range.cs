// The indexer of a span throws IndexOutOfRangeException unless 0 <= index < Length.
// @expect: rejected
// @witness: Corpus.Collections.SpanIndexOutOfRange.At(System.Collections.Immutable.ImmutableArray.Create(1, 2), 2)
// @witness: Corpus.Collections.SpanIndexOutOfRange.At(System.Collections.Immutable.ImmutableArray.Create(1, 2), -1)
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpanIndexOutOfRange
{
    public static int At(ImmutableArray<int> a, int i)
    {
        Spec.Requires(!a.IsDefault && i <= a.Length, "An index up to the length.");
        Spec.Ensures<int>(r => r == a[0], "Any item counts.");
        return a.AsSpan()[i];
    }
}
