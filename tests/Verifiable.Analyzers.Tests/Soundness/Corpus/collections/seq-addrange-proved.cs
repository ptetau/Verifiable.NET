// A correct program: AddRange appends the items in order; CreateRange, ToImmutableArray and ToImmutableList keep them.
// ToImmutableArray of an ImmutableArray is that array, even a default one.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SeqAddRangeProved
{
    public static int Joined(int x, int y)
    {
        Spec.Requires(x > -100 && x < 100 && y > -100 && y < 100, "Small.");
        Spec.Ensures<int>(r => r == x + y * 10, "x then y.");
        var a = ImmutableArray.Create(x).AddRange(ImmutableList.Create(y));
        return a.Length == 2 ? a[0] + a[1] * 10 : 0;
    }

    public static int ListJoined(int x)
    {
        Spec.Ensures<int>(r => r == 3, "Two and one.");
        return ImmutableList.Create(x, x).AddRange(ImmutableArray.Create(x)).Count;
    }

    public static int Copies(int x)
    {
        Spec.Ensures<int>(r => r == x, "The same items.");
        var l = ImmutableArray.CreateRange(ImmutableList.Create(x)).ToImmutableList();
        return l.Count == 1 ? l[0] : 0;
    }

    public static bool DefaultStaysDefault()
    {
        Spec.Ensures<bool>(r => r, "ToImmutableArray returns the array it is given.");
        return default(ImmutableArray<int>).ToImmutableArray().IsDefault;
    }
}
