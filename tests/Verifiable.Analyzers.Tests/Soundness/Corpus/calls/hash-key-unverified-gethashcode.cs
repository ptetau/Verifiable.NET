// #253 review: a hashed set finds a key by its hash code first. This GetHashCode is not verified and gives every call a
// new value, so an equal key is never found, but the model compares keys by equality alone.
// @expect: rejected
// @witness: Corpus.Calls.HashKeyUnverified.Has()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

public static class HkuSeed
{
    public static int Next;
}

[Verifiable]
public sealed record HkuK(int V)
{
    [Unverifiable]
    public override int GetHashCode() => HkuSeed.Next++;
}

[Verifiable]
public static class HashKeyUnverified
{
    public static bool Has()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the second key hashes elsewhere.");
        return ImmutableHashSet<HkuK>.Empty.Add(new HkuK(1)).Contains(new HkuK(1));
    }
}
