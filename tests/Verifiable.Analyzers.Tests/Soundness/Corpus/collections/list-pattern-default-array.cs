// A list pattern reads Length, which throws NullReferenceException on a default ImmutableArray (only [..] reads nothing).
// @expect: rejected
// @witness: Corpus.Collections.ListPatternDefaultArray.IsEmpty(1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ListPatternDefaultArray
{
    public static bool IsEmpty(int x)
    {
        Spec.Ensures<bool>(r => r == (x == 0), "Wrong: the array is default when x is not 0.");
        var xs = x == 0 ? ImmutableArray<int>.Empty : default;
        return xs is [];
    }
}
