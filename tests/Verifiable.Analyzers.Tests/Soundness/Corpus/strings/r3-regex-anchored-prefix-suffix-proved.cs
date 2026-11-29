// Correct: ^ab matches a prefix, cd$ a suffix (or a suffix before a final "\n"); "\z" is the exact end.
// @expect: proved
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AnchoredPrefixSuffix
{
    public static bool Is(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s.StartsWith("ab", StringComparison.Ordinal) || s.EndsWith("cd", StringComparison.Ordinal) || s.EndsWith("cd\n", StringComparison.Ordinal) || s.EndsWith("ef", StringComparison.Ordinal)), "Prefix, suffix or exact suffix.");
        return Regex.IsMatch(s, @"\Aab|cd\Z|ef\z");
    }
}
