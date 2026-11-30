// A correct program: Regex.IsMatch over a ReadOnlySpan<char> with a constant pattern is the string overload's answer.
// @expect: proved
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclRegexSpanProved
{
    public static bool OnlyA(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s == "a"), "Only the one-letter text a.");
        return Regex.IsMatch((ReadOnlySpan<char>)s, "^a\\z");
    }

    public static bool AThenAnything(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s.Length == 2 && s.StartsWith("a", StringComparison.Ordinal)), "An a and one more character, a newline included.");
        ReadOnlySpan<char> span = s;
        return Regex.IsMatch(span, "^a.\\z", RegexOptions.Singleline);
    }
}
