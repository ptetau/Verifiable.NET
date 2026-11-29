// Wrong: in ^a|b$ each anchor binds to its own alternative, so "a" alone matches; it is not "starts with a and ends with b".
// @expect: rejected
// @witness: Corpus.Strings.AnchoredAlternationWrong.Is("a")
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AnchoredAlternationWrong
{
    public static bool Is(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s.StartsWith("a", StringComparison.Ordinal) && s.EndsWith("b", StringComparison.Ordinal)), "Claims both anchors apply.");
        return Regex.IsMatch(s, "^a|b$");
    }
}
