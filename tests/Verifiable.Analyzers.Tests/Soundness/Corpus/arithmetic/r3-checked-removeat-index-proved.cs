// Under [CheckedArithmetic] RemoveAt and Insert with an int index in range change the Count by one.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedRemoveAtIndex
{
    public static int Remove(int i)
    {
        Spec.Requires(i >= 0 && i < 3, "In range.");
        Spec.Ensures<int>(r => r == 2, "One fewer.");
        return ImmutableList.Create(1, 2, 3).RemoveAt(i).Count;
    }

    public static int Insert(int i, int x)
    {
        Spec.Requires(i >= 0 && i <= 3, "In range, the end included.");
        Spec.Ensures<int>(r => r == x, "The new item is at i.");
        return ImmutableList.Create(1, 2, 3).Insert(i, x)[i];
    }
}
