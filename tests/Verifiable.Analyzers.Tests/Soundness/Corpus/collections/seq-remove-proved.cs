// A correct program: Remove takes out the first equal item only, keeps the order, and removes nothing when there is none.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqRemoveProved
{
    public static int Drop(int x)
    {
        Spec.Ensures<int>(r => r == (x == 1 || x == 2 || x == 3 ? 3 : 4), "One item fewer when it is there.");
        return ImmutableList.Create(1, 2, 3, 2).Remove(x).Count;
    }

    public static int AfterDrop()
    {
        Spec.Ensures<int>(r => r == 3, "The first 2 went; the next item moved up.");
        return ImmutableArray.Create(1, 2, 3, 2).Remove(2)[1];
    }

    public static int ClearDefault()
    {
        Spec.Ensures<int>(r => r == 0, "Clear gives Empty, also for a default array.");
        return default(ImmutableArray<int>).Clear().Length;
    }
}
