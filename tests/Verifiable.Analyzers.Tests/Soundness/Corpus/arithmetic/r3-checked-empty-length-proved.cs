// Under [CheckedArithmetic] an empty collection's size is 0 as an int (#184: it used to mix Int and bit-vector sorts).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedEmptyLength
{
    public static int Array()
    {
        Spec.Ensures<int>(r => r == 0, "An empty array has no items.");
        return ImmutableArray<int>.Empty.Length;
    }

    public static int All()
    {
        Spec.Ensures<int>(r => r == 0, "Every empty collection has no items.");
        return ImmutableList<int>.Empty.Count + ImmutableDictionary<int, int>.Empty.Count + ImmutableHashSet<int>.Empty.Count;
    }
}
