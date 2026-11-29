// The rule's first version takes effect on 2026-01-01, so no version applies on 2025-12-31: the dispatcher's
// date precondition fails. The generated dispatcher's Spec.Requires is not checked at run time (generated code is
// not rewritten), and it would silently run the first version, so the run cannot show it.
// @expect: rejected
// @no-witness: the generated dispatcher's Spec.Requires is not checked when the program runs
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[Verifiable]
public static partial class R3EarlyFees
{
    [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
    public static int CleaningV1(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 1000, "At least one night.");
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return 100 / nights;
    }
}

[Verifiable]
public static class R3EarlyFeeCaller
{
    public static int NewYearsEve(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 1000, "A stay length.");
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        return R3EarlyFees.Cleaning(new DateOnly(2025, 12, 31), nights);
    }
}
