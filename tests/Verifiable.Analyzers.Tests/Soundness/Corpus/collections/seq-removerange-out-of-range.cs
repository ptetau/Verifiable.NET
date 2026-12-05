// RemoveRange(index, count) throws ArgumentOutOfRangeException when the range runs past the end, or is negative.
// @expect: rejected
// @witness: Corpus.Collections.SeqRemoveRangeOutOfRange.Drop(2)
// @witness: Corpus.Collections.SeqRemoveRangeOutOfRange.Drop(-1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqRemoveRangeOutOfRange
{
    public static int Drop(int count)
    {
        Spec.Requires(count <= 2, "At most the length.");
        Spec.Ensures<int>(r => r >= 0, "A length.");
        return ImmutableList.Create(1, 2).RemoveRange(1, count).Count;
    }
}
