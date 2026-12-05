// A correct program: the span of a string is the string (a null string gives the empty span), and its slices, indexes and ranges are the string's.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SpanAsSpanProved
{
    public static int NullIsEmpty(string? s)
    {
        Spec.Ensures<int>(r => r == (s == null ? 0 : s.Length), "A null string has an empty span.");
        return s.AsSpan().Length;
    }

    public static int Tail(string? s, int k)
    {
        Spec.Requires(s != null && k >= 0 && k <= s.Length, "A start within the string, or its end.");
        Spec.Ensures<int>(r => r == s.Length - k, "The rest of the string.");
        return s.AsSpan(k).Length;
    }

    public static int Window(string? s, int k, int n)
    {
        Spec.Requires(s != null && k >= 0 && n >= 0 && k <= s.Length - n, "A window inside the string, empty at the end too.");
        Spec.Ensures<int>(r => r == n, "The window's length.");
        return s.AsSpan(k, n).Length;
    }

    public static char First(string? s)
    {
        Spec.Requires(s != null && s.Length > 0, "A first char.");
        Spec.Ensures<char>(r => r == s[0], "The first char of the span is the string's.");
        return s.AsSpan()[0];
    }

    public static char Last(string? s)
    {
        Spec.Requires(s != null && s.Length > 0, "A last char.");
        Spec.Ensures<char>(r => r == s[s.Length - 1], "^1 is the last char.");
        return s.AsSpan()[^1];
    }

    public static int Inner(string? s)
    {
        Spec.Requires(s != null && s.Length >= 2, "Two chars to trim.");
        Spec.Ensures<int>(r => r == s.Length - 2, "Without the first and the last.");
        return s.AsSpan()[1..^1].Length;
    }

    public static char ThroughMemory(string? s, int k)
    {
        Spec.Requires(s != null && k >= 0 && k < s.Length, "A char at k.");
        Spec.Ensures<char>(r => r == s[k], "The memory's span has the same chars.");
        return s.AsMemory().Span[k];
    }

    public static bool IsEmptySpan(string? s)
    {
        Spec.Ensures<bool>(r => r == (s == null || s.Length == 0), "Empty for null and for the empty string.");
        return s.AsSpan().IsEmpty;
    }
}
