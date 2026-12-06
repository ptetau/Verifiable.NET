// #266 review: a [Refined<T>] struct's own GetHashCode was ignored for a hashed key. This one gives every call a new
// value, so the set never finds an equal key.
// @expect: rejected
// @witness: Corpus.Types.ConstrainedStructOwnHash.Has()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public static class CsohSeed
{
    public static int Next;
}

[Refined<int>("Small numbers.")]
public readonly partial record struct CsohH
{
    public static bool IsValid(int value) => value >= 0 && value <= 100;

    [Unverifiable]
    public override int GetHashCode() => CsohSeed.Next++;
}

[Verifiable]
public static class ConstrainedStructOwnHash
{
    public static bool Has()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the second key hashes elsewhere.");
        return ImmutableHashSet<CsohH>.Empty.Add(CsohH.From(1)).Contains(CsohH.From(1));
    }
}
