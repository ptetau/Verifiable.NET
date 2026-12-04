// A correct program: a range within the sequence, at its edges too (an empty range at the end).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqSliceProved
{
    public static int Tail(int start)
    {
        Spec.Requires(start >= 0 && start <= 3, "A start within the array, or its end.");
        Spec.Ensures<int>(r => r == 3 - start, "The rest of the array.");
        return ImmutableArray.Create(10, 20, 30).Slice(start, 3 - start).Length;
    }

    public static int Second(int x)
    {
        Spec.Ensures<int>(r => r == x + 1, "Items 1..2 start with x + 1.");
        Spec.Requires(x > -100 && x < 100, "Small.");
        return ImmutableList.Create(x, x + 1, x + 2).GetRange(1, 2)[0];
    }

    public static int Removed(int x)
    {
        Spec.Requires(x > -100 && x < 100, "Small.");
        Spec.Ensures<int>(r => r == x + 3, "The item after the removed range.");
        var a = ImmutableArray.Create(x, x + 1, x + 2, x + 3).RemoveRange(1, 2);
        return a.Length == 2 ? a[1] : 0;
    }

    public static int RemoveNothingAtTheEnd()
    {
        Spec.Ensures<int>(r => r == 2, "An empty range at the end removes nothing.");
        return ImmutableList.Create(1, 2).RemoveRange(2, 0).Count;
    }
}
