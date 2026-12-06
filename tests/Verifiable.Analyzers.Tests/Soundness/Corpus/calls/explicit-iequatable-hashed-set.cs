// #266 review: a hashed set compares keys with EqualityComparer<K>.Default, which runs K's explicit
// IEquatable<K>.Equals, not the comparison of fields the model held.
// @expect: rejected
// @witness: Corpus.Calls.ExplicitIEquatableSet.Has()
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record EiesK(int V) : IEquatable<EiesK>
{
    bool IEquatable<EiesK>.Equals(EiesK? o) => o is not null;

    public override int GetHashCode() => 0;
}

[Verifiable]
public static class ExplicitIEquatableSet
{
    public static bool Has()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: the set finds K(1) under K(2).");
        return ImmutableHashSet<EiesK>.Empty.Add(new EiesK(1)).Contains(new EiesK(2));
    }
}
