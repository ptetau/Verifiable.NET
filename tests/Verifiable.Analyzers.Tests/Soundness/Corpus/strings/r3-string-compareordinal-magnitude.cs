// string.CompareOrdinal returns a difference, not only -1, 0 or 1: ("a", "B") gives 31.
// @expect: rejected
// @witness: Corpus.Strings.CmpMagnitude.Cmp("a", "B")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class CmpMagnitude
{
    public static int Cmp(string a, string b)
    {
        Spec.Ensures<int>(r => r >= -1 && r <= 1, "Claims a sign.");
        return string.CompareOrdinal(a, b);
    }
}
