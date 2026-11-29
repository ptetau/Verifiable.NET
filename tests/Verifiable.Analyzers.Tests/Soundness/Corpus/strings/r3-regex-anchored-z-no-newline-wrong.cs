// Wrong: \z is the exact end, but \Z (like $) also matches before a final newline; "ab\n" matches ab\Z.
// @expect: rejected
// @witness: Corpus.Strings.AnchoredBigZ.Is("ab\n")
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class AnchoredBigZ
{
    public static bool Is(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == s.EndsWith("ab", StringComparison.Ordinal), "Claims ab\\Z is EndsWith ab.");
        return Regex.IsMatch(s, @"ab\Z");
    }
}
