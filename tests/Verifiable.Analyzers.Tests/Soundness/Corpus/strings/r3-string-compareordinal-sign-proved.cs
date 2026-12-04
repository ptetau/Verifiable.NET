// Correct: CompareOrdinal is antisymmetric in sign, and zero exactly on equal strings.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class CmpSign
{
    public static bool Sign(string? a, string? b)
    {
        Spec.Ensures<bool>(r => r, "A consistent order.");
        return (string.CompareOrdinal(a, b) < 0) == (string.CompareOrdinal(b, a) > 0)
            && (string.Compare(a, b, StringComparison.Ordinal) == 0) == (a == b);
    }
}
