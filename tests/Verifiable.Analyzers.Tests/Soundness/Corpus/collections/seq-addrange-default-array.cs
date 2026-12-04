// A default ImmutableArray passed as the items of AddRange or CreateRange throws (InvalidOperationException), and
// ToImmutableList of one throws too.
// @expect: rejected
// @witness: Corpus.Collections.SeqAddRangeDefaultArray.Append(1)
// @witness: Corpus.Collections.SeqAddRangeDefaultArray.Copy(1)
// @witness: Corpus.Collections.SeqAddRangeDefaultArray.AsList(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqAddRangeDefaultArray
{
    public static int Append(int x)
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: nothing added.");
        return ImmutableList.Create(x).AddRange(default(ImmutableArray<int>)).Count;
    }

    public static int Copy(int x)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: an empty copy.");
        return ImmutableArray.CreateRange(default(ImmutableArray<int>)).Length;
    }

    public static int AsList(int x)
    {
        Spec.Ensures<int>(r => r == 0, "Wrong: an empty list.");
        return default(ImmutableArray<int>).ToImmutableList().Count;
    }
}
