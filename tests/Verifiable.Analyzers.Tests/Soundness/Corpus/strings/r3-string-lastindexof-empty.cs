// LastIndexOf("", Ordinal) is the length of the text, not the last index.
// @expect: rejected
// @witness: Corpus.Strings.LastEmpty.Last("abc")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class LastEmpty
{
    public static int Last(string s)
    {
        Spec.Requires(s != null && s.Length > 0, "Non-empty text.");
        Spec.Ensures<int>(r => r == s.Length - 1, "Claims the last index.");
        return s.LastIndexOf("", StringComparison.Ordinal);
    }
}
