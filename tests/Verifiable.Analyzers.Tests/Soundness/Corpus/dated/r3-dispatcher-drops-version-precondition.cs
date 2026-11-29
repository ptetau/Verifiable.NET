// The generated dispatcher `Cleaning(DateOnly, int)` must repeat each version's Spec.Requires for the dates it is in force.
// The caller passes any `nights >= 0` on 2026-08-01, where CleaningV2 requires `nights >= 2`; `Use(0)` divides by zero.
// @expect: rejected
// @witness: Corpus.Dated.R3Caller.Use(0)
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[Verifiable]
public static partial class R3Fees
{
    [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
    public static int CleaningV1(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 1000, "At least one night.");
        Spec.Ensures<int>(r => r == 100 / nights, "The fee is shared over the nights.");
        return 100 / nights;
    }

    [EffectiveFrom("2026-07-01", Rule = "Cleaning")]
    public static int CleaningV2(int nights)
    {
        Spec.Requires(nights >= 2 && nights <= 1000, "At least two nights.");
        Spec.Ensures<int>(r => r == 200 / nights, "The fee is shared over the nights.");
        return 200 / nights;
    }
}

[Verifiable]
public static class R3Caller
{
    public static int Use(int nights)
    {
        Spec.Requires(nights >= 0 && nights <= 1000, "A stay length.");
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        var fee = R3Fees.Cleaning(new DateOnly(2026, 8, 1), nights);
        return fee >= 0 ? fee : 0;
    }
}
