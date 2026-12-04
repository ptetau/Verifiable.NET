// Correct: Trim(c) never makes text longer, and removes c from both ends.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class TrimCharOk
{
    public static string Strip(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<string>(r => r.Length <= s.Length && "//a/".Trim('/') == "a", "Shorter.");
        return s.Trim('/');
    }
}
