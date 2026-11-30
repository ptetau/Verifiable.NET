// Regex.IsMatch over a span with ^a\z matches only "a"; any other non-empty text, "b" included, does not match.
// @expect: rejected
// @witness: Corpus.Calls.BclRegexSpanWrongClaim.Run("b")
using System;
using System.Text.RegularExpressions;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclRegexSpanWrongClaim
{
    public static bool Run(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r == (s.Length > 0), "Claims any non-empty text matches.");
        ReadOnlySpan<char> span = s;
        return Regex.IsMatch(span, "^a\\z");
    }
}
