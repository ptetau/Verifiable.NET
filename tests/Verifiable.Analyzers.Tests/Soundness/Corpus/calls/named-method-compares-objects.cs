// Two lists with the same items are equal to the prover in part, but == on them asks which object it is.
// @expect: rejected
// @no-witness: refused because the prover cannot see what the method reads
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class NamedMethodComparesObjects
{
    public static bool SameArray(ImmutableArray<int> a, ImmutableArray<int> b)
    {
        var same = a == b;
        return same;
    }

    public static bool Always(int x)
    {
        Spec.Ensures<bool>(r => r == SameArray(ImmutableArray.Create(x), ImmutableArray.Create(x)), "Wrong: two arrays.");
        var a = ImmutableArray.Create(x);
        return SameArray(a, a);
    }
}
