// A correct program: ^k counts from the end of a string, and a range a..b is Substring(a, b - a), with the ends given as indexes from either side.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class IndexFromEndProved
{
    public static char Last(string? s)
    {
        Spec.Requires(s != null && s.Length > 0, "A last char.");
        Spec.Ensures<char>(r => r == s[s.Length - 1], "^1 is the last char.");
        return s[^1];
    }

    public static char FromEnd(string? s, int k)
    {
        Spec.Requires(s != null && k >= 1 && k <= s.Length, "k from the end, within the string.");
        Spec.Ensures<char>(r => r == s[s.Length - k], "^k is Length - k.");
        return s[^k];
    }

    public static int Inner(string? s)
    {
        Spec.Requires(s != null && s.Length >= 2, "Two chars to trim.");
        Spec.Ensures<int>(r => r == s.Length - 2, "Without the first and the last.");
        return s[1..^1].Length;
    }

    public static string Head(string? s, int k)
    {
        Spec.Requires(s != null && k >= 0 && k <= s.Length, "A prefix.");
        Spec.Ensures<string>(r => r == s.Substring(0, k), "..k is the first k chars.");
        return s[..k];
    }

    public static string Tail(string? s, int k)
    {
        Spec.Requires(s != null && k >= 0 && k <= s.Length, "A suffix start.");
        Spec.Ensures<string>(r => r == s.Substring(k), "k.. is the rest.");
        return s[k..];
    }

    public static string DropLast(string? s, int k)
    {
        Spec.Requires(s != null && k >= 0 && k <= s.Length, "k chars to drop.");
        Spec.Ensures<string>(r => r == s.Substring(0, s.Length - k), "..^k drops the last k.");
        return s[..^k];
    }

    public static string Everything(string? s)
    {
        Spec.Requires(s != null, "A string.");
        Spec.Ensures<string>(r => r == s, "The whole range is the string.");
        return s[..];
    }

    public static int Empty(string? s)
    {
        Spec.Requires(s != null, "A string.");
        Spec.Ensures<int>(r => r == 0, "An empty range at the end.");
        return s[^0..].Length;
    }
}
