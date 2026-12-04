// ToLowerInvariant maps the Kelvin sign to the ASCII 'k', so non-ASCII text can become ASCII.
// @expect: rejected
// @witness: Corpus.Strings.LowerKelvinText.Lower("\u212A")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class LowerKelvinText
{
    public static string Lower(string s)
    {
        Spec.Requires(s != null && s.Length == 1 && s[0] >= 128, "One non-ASCII code unit.");
        Spec.Ensures<string>(r => r[0] >= 128, "Claims it stays non-ASCII.");
        return s.ToLowerInvariant();
    }
}
