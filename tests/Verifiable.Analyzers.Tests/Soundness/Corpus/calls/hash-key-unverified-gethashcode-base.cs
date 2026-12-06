// #253 review: the derived record's compiler-written GetHashCode calls its base record's, which is not verified.
// @expect: rejected
// @witness: Corpus.Calls.HashKeyUnverifiedBase.Has()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

public static class HkubSeed
{
    public static int Next;
}

[Verifiable]
public record HkubB
{
    public int X { get; init; }

    [Unverifiable]
    public override int GetHashCode() => HkubSeed.Next++;
}

[Verifiable]
public sealed record HkubD : HkubB
{
    public int Y { get; init; }
}

[Verifiable]
public static class HashKeyUnverifiedBase
{
    public static bool Has()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the second key hashes elsewhere.");
        return ImmutableDictionary<HkubD, int>.Empty.Add(new HkubD { X = 1, Y = 1 }, 1).ContainsKey(new HkubD { X = 1, Y = 1 });
    }
}
