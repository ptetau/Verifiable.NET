// #253 review: the key's compiler-written GetHashCode hashes its field, whose GetHashCode is not verified.
// @expect: rejected
// @witness: Corpus.Calls.HashKeyUnverifiedField.Has()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

public static class HkufSeed
{
    public static int Next;
}

[Verifiable]
public sealed record HkufJ(int V)
{
    [Unverifiable]
    public override int GetHashCode() => HkufSeed.Next++;
}

[Verifiable]
public readonly record struct HkufK(HkufJ Inner);

[Verifiable]
public static class HashKeyUnverifiedField
{
    public static bool Has()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the second key hashes elsewhere.");
        return ImmutableHashSet<HkufK>.Empty.Add(new HkufK(new HkufJ(1))).Contains(new HkufK(new HkufJ(1)));
    }
}
