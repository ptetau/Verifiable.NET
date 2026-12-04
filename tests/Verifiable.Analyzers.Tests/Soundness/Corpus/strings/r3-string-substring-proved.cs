// Correct: Substring(start, length) has that length, and the two halves give the text back.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SubOk
{
    public static string Head(string s, int n)
    {
        Spec.Requires(s != null && n >= 0 && n <= s.Length, "A prefix length.");
        Spec.Ensures<string>(r => r.Length == n && r + s.Substring(n) == s, "A prefix.");
        return s.Substring(0, n);
    }
}
