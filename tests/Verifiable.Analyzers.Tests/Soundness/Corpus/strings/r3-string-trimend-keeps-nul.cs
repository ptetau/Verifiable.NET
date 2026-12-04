// TrimEnd() does not remove a trailing NUL: "a\0" keeps its length 2.
// @expect: rejected
// @witness: Corpus.Strings.TrimEndNul.Len("a\0")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class TrimEndNul
{
    public static int Len(string s)
    {
        Spec.Requires(s != null && s.Length == 2 && s[1] == '\0', "Ends with NUL.");
        Spec.Ensures<int>(r => r == 1, "Claims the NUL is trimmed.");
        return s.TrimEnd().Length;
    }
}
