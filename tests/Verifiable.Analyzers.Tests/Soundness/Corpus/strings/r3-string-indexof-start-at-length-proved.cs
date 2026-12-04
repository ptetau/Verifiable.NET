// Correct: IndexOf may start at Length, where only the empty needle is found.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class IndexAtEnd
{
    public static bool AtEnd(string s)
    {
        Spec.Requires(s != null, "Text is given.");
        Spec.Ensures<bool>(r => r, "Searches from the end.");
        return s.IndexOf('a', s.Length) == -1 && s.IndexOf("", s.Length, StringComparison.Ordinal) == s.Length;
    }
}
