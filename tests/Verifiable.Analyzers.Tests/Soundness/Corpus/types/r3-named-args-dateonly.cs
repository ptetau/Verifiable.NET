// new DateOnly(year: 2024, day: 1, month: 2) is 1 February, not 2 January.
// @expect: rejected
// @witness: Corpus.Types.NamedDate.IsSecondOfJanuary(0)
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class NamedDate
{
    public static bool IsSecondOfJanuary(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<bool>(r => r, "The named arguments give 2 January.");
        return new DateOnly(year: 2024, day: 1, month: 2) == new DateOnly(2024, 1, 2);
    }
}
