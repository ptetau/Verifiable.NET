// s[-1] throws IndexOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Strings.IndexNeg.At("ab", -1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class IndexNeg
{
    public static char At(string s, int i)
    {
        Spec.Requires(s != null && i >= -1 && i < s.Length, "Index in -1..Length-1.");
        return s[i];
    }
}
