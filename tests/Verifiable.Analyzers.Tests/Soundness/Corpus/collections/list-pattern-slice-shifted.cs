// The slice of [_, .. var mid, _] starts at the second item: mid[0] is the second item, not the third.
// @expect: rejected
// @witness: Corpus.Collections.ListPatternSliceShifted.Middle(1, 2, 3, 4)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ListPatternSliceShifted
{
    public static int Middle(int a, int b, int c, int d)
    {
        Spec.Ensures<int>(r => r == c, "Wrong: the slice starts at b.");
        return ImmutableArray.Create(a, b, c, d) is [_, .. var mid, _] ? mid[0] : 0;
    }
}
