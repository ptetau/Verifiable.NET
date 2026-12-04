// char.IsBetween with max below min wraps around: IsBetween('a', 'z', 'a') is true.
// @expect: rejected
// @witness: Corpus.Strings.BetweenReversed.Between('a')
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class BetweenReversed
{
    public static bool Between(char c)
    {
        Spec.Ensures<bool>(r => !r, "Claims an empty range matches nothing.");
        return char.IsBetween(c, 'z', 'a');
    }
}
