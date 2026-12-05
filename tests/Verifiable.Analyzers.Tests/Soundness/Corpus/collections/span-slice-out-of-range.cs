// Slice(start, length) of a span throws ArgumentOutOfRangeException unless 0 <= start, 0 <= length and start + length <= Length.
// @expect: rejected
// @witness: Corpus.Collections.SpanSliceOutOfRange.Piece(System.Collections.Immutable.ImmutableArray.Create(1, 2), 1, 2)
// @witness: Corpus.Collections.SpanSliceOutOfRange.Rest(System.Collections.Immutable.ImmutableArray.Create(1, 2), 3)
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpanSliceOutOfRange
{
    public static int Piece(ImmutableArray<int> a, int start, int n)
    {
        Spec.Requires(!a.IsDefault && start >= 0 && n >= 0 && start <= a.Length, "A start within the array.");
        Spec.Ensures<int>(r => r == n, "The slice's length.");
        return a.AsSpan().Slice(start, n).Length;
    }

    public static int Rest(ImmutableArray<int> a, int start)
    {
        Spec.Requires(!a.IsDefault && start >= 0, "A start.");
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return a.AsSpan().Slice(start).Length;
    }
}
