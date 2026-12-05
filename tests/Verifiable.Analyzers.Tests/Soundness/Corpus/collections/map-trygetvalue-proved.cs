// A correct program: TryGetValue says whether the key is there and puts its value, or default, in the out local.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class MapTryGetValueProved
{
    public static int Lookup(int k, int v)
    {
        Spec.Ensures<int>(r => r == (k == 1 ? v : k == 2 ? 20 : -1), "The value of a key that is there, else -1.");
        var d = ImmutableDictionary<int, int>.Empty.Add(1, v).Add(2, 20);
        return d.TryGetValue(k, out var found) ? found : -1;
    }

    public static int Missing(int k)
    {
        Spec.Ensures<int>(r => r == 0, "default(int) when the key is not there.");
        ImmutableDictionary<int, int>.Empty.TryGetValue(k, out var found);
        return found;
    }

    public static bool EmptyAfterClear(int k)
    {
        Spec.Ensures<bool>(r => r, "Clear leaves nothing.");
        var d = ImmutableDictionary<int, int>.Empty.Add(k, k).Clear();
        return d.IsEmpty && !d.ContainsKey(k) && d.GetValueOrDefault(k, 7) == 7;
    }
}
