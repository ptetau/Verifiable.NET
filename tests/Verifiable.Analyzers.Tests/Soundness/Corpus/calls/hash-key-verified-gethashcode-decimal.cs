// #266 review: a GetHashCode written by hand is refused for a hashed key even when it is verified. 1.0m and 1.00m are
// equal decimals, but this hash reads their text, which differs, so the set does not find the equal key.
// @expect: rejected
// @witness: Corpus.Calls.HashKeyVerifiedDecimal.Has()
using System.Collections.Immutable;
using System.Globalization;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record HkvmK(decimal M)
{
    public override int GetHashCode() => M.ToString(CultureInfo.InvariantCulture).Length;
}

[Verifiable]
public static class HashKeyVerifiedDecimal
{
    public static bool Has()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the equal key hashes elsewhere.");
        return ImmutableHashSet<HkvmK>.Empty.Add(new HkvmK(1.0m)).Contains(new HkvmK(1.00m));
    }
}
