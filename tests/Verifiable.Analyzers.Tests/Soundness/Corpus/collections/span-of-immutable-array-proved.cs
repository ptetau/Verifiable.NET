// A correct program: ImmutableArray<T>.AsSpan() is a span over the same items, and an empty one for a default array (where Length itself throws).
// @expect: proved
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class SpanOfImmutableArrayProved
{
    public static int Items(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault, "An array.");
        Spec.Ensures<int>(r => r == a.Length, "The span has the array's length.");
        return a.AsSpan().Length;
    }

    public static int DefaultIsEmpty(ImmutableArray<int> a)
    {
        Spec.Requires(a.IsDefault, "A default array.");
        Spec.Ensures<int>(r => r == 0, "Its span is empty.");
        return a.AsSpan().Length;
    }

    public static int At(ImmutableArray<int> a, int i)
    {
        Spec.Requires(!a.IsDefault && i >= 0 && i < a.Length, "An index.");
        Spec.Ensures<int>(r => r == a[i], "The span reads the array's item.");
        return a.AsSpan()[i];
    }

    public static int Rest(ImmutableArray<int> a, int k)
    {
        Spec.Requires(!a.IsDefault && k >= 0 && k <= a.Length, "A start within the array, or its end.");
        Spec.Ensures<int>(r => r == a.Length - k, "A slice from k.");
        return a.AsSpan().Slice(k).Length;
    }

    public static int Piece(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length >= 3, "Three items.");
        Spec.Ensures<int>(r => r == a[2], "Slice(1, 2) starts at item 1, so its item 1 is item 2.");
        return a.AsSpan().Slice(1, 2)[1];
    }

    public static bool Nothing(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault, "An array.");
        Spec.Ensures<bool>(r => r == (a.Length == 0), "IsEmpty is Length == 0.");
        return a.AsSpan().IsEmpty;
    }

    public static int Created()
    {
        Spec.Ensures<int>(r => r == 30, "The span of Create(10, 20, 30).");
        ReadOnlySpan<int> s = ImmutableArray.Create(10, 20, 30).AsSpan();
        return s[^1];
    }

    public static int ThroughMemory(ImmutableArray<int> a, int i)
    {
        Spec.Requires(!a.IsDefault && i >= 0 && i < a.Length, "An index.");
        Spec.Ensures<int>(r => r == a[i], "The memory's span reads the same items.");
        return a.AsMemory().Span[i];
    }

    public static int MemorySlice(ImmutableArray<int> a)
    {
        Spec.Requires(!a.IsDefault && a.Length >= 2, "Two items.");
        Spec.Ensures<int>(r => r == a.Length - 1, "Slice(1) drops the first.");
        return a.AsMemory().Slice(1).Length;
    }
}
