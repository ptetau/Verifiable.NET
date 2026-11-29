// Wrong: b$ also matches "b\n" (the $ matches before a final newline), so it is not the same as EndsWith("b").
// @expect: rejected
// @witness: Corpus.Strings.AnchoredDollarNewline.Is("b\n")
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AnchoredDollarNewline
{
    public static bool Is(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == s.EndsWith("b", StringComparison.Ordinal), "Claims b$ is EndsWith b.");
        return Regex.IsMatch(s, "b$");
    }
}
