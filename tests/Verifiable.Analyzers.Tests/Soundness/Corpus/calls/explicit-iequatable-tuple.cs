// #266 review: a tuple's Equals compares each element with EqualityComparer<T>.Default, which runs a record struct's
// explicit IEquatable<T>.Equals.
// @expect: rejected
// @witness: Corpus.Calls.ExplicitIEquatableTuple.Eq()
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public readonly record struct EietK(int V) : IEquatable<EietK>
{
    bool IEquatable<EietK>.Equals(EietK o) => true;

    public override int GetHashCode() => 0;
}

[Verifiable]
public static class ExplicitIEquatableTuple
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: the element's explicit Equals says they are equal.");
        return (new EietK(1), 0).Equals((new EietK(2), 0));
    }
}
