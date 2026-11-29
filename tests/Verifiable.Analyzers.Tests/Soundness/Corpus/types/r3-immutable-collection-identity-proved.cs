// A correct program: a record holding the same list, dictionary and set is == to the original (they compare by reference).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Shelf(ImmutableList<int> Items, ImmutableDictionary<int, int> Prices, ImmutableHashSet<int> Tags, int Count);

[Verifiable]
public static class ImmutableCollectionIdentity
{
    public static bool Unchanged(Shelf shelf, int n)
    {
        Spec.Ensures<bool>(r => r == true, "Only the count changed, and back.");
        var moved = shelf with { Count = n };
        var back = new Shelf(moved.Items, moved.Prices, moved.Tags, shelf.Count);
        return back == shelf && (moved with { Count = shelf.Count }) == shelf;
    }

    public static bool Different(int x)
    {
        Spec.Requires(x >= 0 && x <= 1000, "A small item.");
        Spec.Ensures<bool>(r => r == false, "Different items are never the same list.");
        var a = new Shelf(ImmutableList<int>.Empty.Add(x), ImmutableDictionary<int, int>.Empty, ImmutableHashSet<int>.Empty, 0);
        var b = new Shelf(ImmutableList<int>.Empty.Add(x + 1), ImmutableDictionary<int, int>.Empty, ImmutableHashSet<int>.Empty, 0);
        return a == b;
    }

    public static bool EmptyIsShared()
    {
        Spec.Ensures<bool>(r => r == true, "Empty is one object.");
        var a = new Shelf(ImmutableList<int>.Empty, ImmutableDictionary<int, int>.Empty, ImmutableHashSet<int>.Empty, 0);
        var b = new Shelf(ImmutableList<int>.Empty, ImmutableDictionary<int, int>.Empty, ImmutableHashSet<int>.Empty, 0);
        return a == b;
    }
}
