// Right: named arguments bind by name, so new DateOnly(year: 2024, day: 1, month: 2) is 1 February.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class NamedDateProved
{
    public static bool IsFirstOfFebruary(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<bool>(r => r, "The named arguments give 1 February.");
        return new DateOnly(year: 2024, day: 1, month: 2) == new DateOnly(2024, 2, 1);
    }
}
