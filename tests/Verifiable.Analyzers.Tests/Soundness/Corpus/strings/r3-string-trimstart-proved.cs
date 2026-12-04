// Correct: TrimStart removes only leading white space; text that starts with none is unchanged.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class TrimStartOk
{
    public static string Lead(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<string>(r => r.Length <= s.Length && (s.Length == 0 || char.IsWhiteSpace(s[0]) || r == s), "Leading only.");
        return s.TrimStart();
    }
}
