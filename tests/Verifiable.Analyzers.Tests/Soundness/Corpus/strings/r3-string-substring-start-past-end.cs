// Substring(start) throws when start is past the end of the text.
// @expect: rejected
// @witness: Corpus.Strings.SubPast.Tail("ab", 3)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SubPast
{
    public static string Tail(string s, int i)
    {
        Spec.Requires(s != null && i >= 0 && i <= s.Length + 1, "Start in 0..Length+1.");
        return s.Substring(i);
    }
}
