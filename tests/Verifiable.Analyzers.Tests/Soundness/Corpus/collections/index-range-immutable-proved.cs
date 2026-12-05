// A correct program: ^k and a..b on an ImmutableArray (Length and Slice) and on an ImmutableList (Count and the indexer).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexRangeImmutableProved
{
    public static int Last(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length > 0, "A last item.");
        Spec.Ensures<int>(r => r == a[a.Length - 1], "^1 is the last item.");
        return a[^1];
    }

    public static int ListLast(ImmutableList<int> l)
    {
        Spec.Requires(l is not null && l.Count >= 2, "Two items.");
        Spec.Ensures<int>(r => r == l[l.Count - 2], "^2 is the one before the last.");
        return l[^2];
    }

    public static int Middle(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length >= 2, "Two items to trim.");
        Spec.Ensures<int>(r => r == a.Length - 2, "Without the first and the last.");
        return a[1..^1].Length;
    }

    public static int FirstOfRest(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length >= 2, "Two items.");
        Spec.Ensures<int>(r => r == a[1], "a[1..] starts at item 1.");
        return a[1..][0];
    }

    public static bool All(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault, "An array.");
        Spec.Ensures<bool>(r => r, "a[..] has them all.");
        return a[..].Length == a.Length;
    }

    public static int Var(ImmutableArray<int> a, int k)
    {
        Spec.Requires(!a.IsDefault && k >= 1 && k <= a.Length, "k from the end, within the array.");
        Spec.Ensures<int>(r => r == a[a.Length - k], "^k is Length - k.");
        return a[^k];
    }
}
