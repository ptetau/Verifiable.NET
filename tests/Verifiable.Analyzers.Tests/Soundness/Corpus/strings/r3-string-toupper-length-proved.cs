// Correct: ToUpperInvariant and ToLowerInvariant keep the length, also for surrogates and odd code units.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class CaseLength
{
    public static bool Same(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r, "Same length.");
        return s.ToUpperInvariant().Length == s.Length && s.ToLowerInvariant().Length == s.Length;
    }
}
