// A record class key may be null, and ImmutableDictionary throws ArgumentNullException for a null key.
// @expect: rejected
// @witness: Corpus.Collections.MapRecordKeyNull.Has(true)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

public sealed record Key(int Id);

[Verifiable]
public static class MapRecordKeyNull
{
    public static bool Has(bool none)
    {
        Spec.Ensures<bool>(r => !r, "Nothing in an empty map.");
        Key? k = none ? null : new Key(1);
        return ImmutableDictionary<Key, int>.Empty.ContainsKey(k!);
    }
}
