// Correct: IsBetween with min <= max is the closed range.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class BetweenRange
{
    public static bool InRange(char c, char lo, char hi)
    {
        Spec.Requires(lo <= hi, "A range.");
        Spec.Ensures<bool>(r => r == (c >= lo && c <= hi), "The closed range.");
        return char.IsBetween(c, lo, hi);
    }
}
