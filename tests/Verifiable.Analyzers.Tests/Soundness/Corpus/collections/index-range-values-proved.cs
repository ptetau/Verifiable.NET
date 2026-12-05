// A correct program: Index and Range as values: ^k is an Index from the end, and a..b a Range of two of them.
// @expect: proved
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexRangeValuesProved
{
    public static int Offset(int n)
    {
        Spec.Requires(n >= 0 && n <= 100, "A length.");
        Spec.Ensures<int>(r => r == n - 2, "^2 of n items is at n - 2.");
        Index i = ^2;
        return i.GetOffset(n);
    }

    public static bool FromEnd(int k)
    {
        Spec.Requires(k >= 0, "A distance.");
        Spec.Ensures<bool>(r => r, "^k is from the end, k is not.");
        Index end = ^k;
        Index start = k;
        return end.IsFromEnd && !start.IsFromEnd && end.Value == k && start.Value == k;
    }

    public static int Cut(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length == 5, "Five items.");
        Spec.Ensures<int>(r => r == 3, "1..^1 is three of five.");
        Range middle = 1..^1;
        return a[middle].Length;
    }

    public static int Ends()
    {
        Spec.Ensures<int>(r => r == 1, "Range.All is 0..^0: only its end is from the end, and both values are 0.");
        var all = Range.All;
        return (all.Start.IsFromEnd ? 1 : 0) + (all.End.IsFromEnd ? 1 : 0) + all.Start.Value + all.End.Value;
    }

    public static bool Same(int k)
    {
        Spec.Requires(k >= 0, "A distance.");
        Spec.Ensures<bool>(r => r, "Two indexes from the end are equal when their distances are.");
        return (^k).Equals(Index.FromEnd(k)) && !(^k).Equals((Index)k);
    }
}
