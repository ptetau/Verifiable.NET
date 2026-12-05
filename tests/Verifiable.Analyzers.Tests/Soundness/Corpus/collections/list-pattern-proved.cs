// A correct program: list patterns on ImmutableArray and ImmutableList read the length, then the items (those after
// a slice from the end), and a switch over them covers every length.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class ListPatternProved
{
    public static long Ends(int a, int b, int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Up to three items.");
        Spec.Ensures<long>(r => r == (n == 0 ? 0 : n == 1 ? a : n == 2 ? (long)a + b : (long)a + a), "The first and last items.");
        var xs = n == 0 ? ImmutableArray<int>.Empty : n == 1 ? ImmutableArray.Create(a) : n == 2 ? ImmutableArray.Create(a, b) : ImmutableArray.Create(a, b, a);
        return xs switch
        {
            [] => 0,
            [var only] => only,
            [var first, .., var last] => (long)first + last,
        };
    }

    public static int Middle(int a, int b, int c, int d)
    {
        Spec.Ensures<int>(r => r == b, "The slice between the ends starts at the second item.");
        return ImmutableArray.Create(a, b, c, d) is [_, .. var mid, _] && mid.Length == 2 ? mid[0] : 0;
    }

    public static int Size(int a, int n)
    {
        Spec.Requires(n >= 0 && n <= 2, "Up to two items.");
        Spec.Ensures<int>(r => r == n, "Its length.");
        var xs = n == 0 ? ImmutableList<int>.Empty : n == 1 ? ImmutableList.Create(a) : ImmutableList.Create(a, a);
        return xs switch { [] => 0, [_] => 1, [_, _, ..] => 2 };
    }

    public static bool Anything(int a)
    {
        Spec.Ensures<bool>(r => r, "[..] matches every array, a default one too, without reading it.");
        return default(ImmutableArray<int>) is [..];
    }
}
