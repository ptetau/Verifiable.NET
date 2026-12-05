// Slice and GetRange throw ArgumentOutOfRangeException unless 0 <= start, 0 <= count and start + count <= the length.
// @expect: rejected
// @witness: Corpus.Collections.SeqSliceOutOfRange.Tail(2)
// @witness: Corpus.Collections.SeqSliceOutOfRange.Tail(-1)
// @witness: Corpus.Collections.SeqSliceOutOfRange.Middle(2)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqSliceOutOfRange
{
    public static int Tail(int start)
    {
        Spec.Requires(start <= 2, "At most the length.");
        Spec.Ensures<int>(r => r == 1, "Wrong: one item from start.");
        return ImmutableArray.Create(1, 2).Slice(start, 1).Length;
    }

    public static int Middle(int start)
    {
        Spec.Requires(start >= 0 && start <= 2, "A start within the list.");
        Spec.Ensures<int>(r => r == 1, "Wrong: one item from start.");
        return ImmutableList.Create(1, 2).GetRange(start, 1).Count;
    }
}
