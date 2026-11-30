// Regex.IsMatch over a span with RegexOptions.Singleline lets . match a newline: "a\nb" matches, though the contract says it does not.
// @expect: rejected
// @witness: Corpus.Calls.BclRegexSpanOptions.Run("a\nb")
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclRegexSpanOptions
{
    public static bool Run(string s)
    {
        Spec.Requires(s == "a\nb", "A newline between the letters.");
        Spec.Ensures<bool>(r => !r, "Claims . does not match a newline.");
        return Regex.IsMatch((ReadOnlySpan<char>)s, "^a.b\\z", RegexOptions.Singleline);
    }
}
