// ImmutableDictionary<string, int> throws ArgumentNullException when a null key is passed to ContainsKey, SetItem, GetValueOrDefault, Remove, or Add.
// @expect: rejected
// @witness: Corpus.Types.ImmutableDictNullKey.Contains(null!)
// @witness: Corpus.Types.ImmutableDictNullKey.Set(null!)
// @witness: Corpus.Types.ImmutableDictNullKey.GetOrDefault(null!)
// @witness: Corpus.Types.ImmutableDictNullKey.Rem(null!)
// @witness: Corpus.Types.ImmutableDictNullKey.AddKey(null!)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class ImmutableDictNullKey
{
    public static bool Contains(string key)
    {
        Spec.Ensures<bool>(r => r == false, "Empty dict has no keys.");
        return ImmutableDictionary<string, int>.Empty.ContainsKey(key);
    }

    public static ImmutableDictionary<string, int> Set(string key)
    {
        Spec.Ensures<ImmutableDictionary<string, int>>(r => r.Count == 1, "Count is 1.");
        return ImmutableDictionary<string, int>.Empty.SetItem(key, 1);
    }

    public static int GetOrDefault(string key)
    {
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns an int without throwing.");
        return ImmutableDictionary<string, int>.Empty.GetValueOrDefault(key);
    }

    public static ImmutableDictionary<string, int> Rem(string key)
    {
        Spec.Ensures<ImmutableDictionary<string, int>>(r => r.Count == 0, "Empty dict stays empty.");
        return ImmutableDictionary<string, int>.Empty.Remove(key);
    }

    public static ImmutableDictionary<string, int> AddKey(string key)
    {
        Spec.Ensures<ImmutableDictionary<string, int>>(r => r.Count == 1, "Count is 1.");
        return ImmutableDictionary<string, int>.Empty.Add(key, 1);
    }
}
