// The set algebra throws ArgumentNullException for a null other set.
// @expect: rejected
// @witness: Corpus.Collections.SetAlgebraNullOther.Both(true)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SetAlgebraNullOther
{
    public static bool Both(bool none)
    {
        Spec.Ensures<bool>(r => !r, "Nothing overlaps an empty set.");
        ImmutableHashSet<int>? other = none ? null : ImmutableHashSet<int>.Empty;
        return ImmutableHashSet<int>.Empty.Overlaps(other!);
    }
}
