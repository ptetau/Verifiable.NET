// A caller that meets the precondition of the version in force on each date it passes, and relies on that
// version's postcondition: proved through the dispatcher's guarded contracts.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[Verifiable]
public static partial class R3StayFees
{
    [EffectiveFrom("2026-01-01", Rule = "Cleaning")]
    public static int CleaningV1(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 1000, "At least one night.");
        Spec.Ensures<int>(r => r == 100 / nights, "The fee is shared over the nights.");
        return 100 / nights;
    }

    // A different parameter name, and no postcondition beyond the range of its result.
    [EffectiveFrom("2026-07-01", Rule = "Cleaning")]
    public static int CleaningV2(int stay)
    {
        Spec.Requires(stay >= 2 && stay <= 1000, "At least two nights.");
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "At most 100.");
        return 200 / stay / 2;
    }
}

[Verifiable]
public static class R3StayCaller
{
    public static int Winter(int nights)
    {
        Spec.Requires(nights >= 1 && nights <= 1000, "A stay length.");
        Spec.Ensures<int>(r => r == 100 / nights, "The first version's fee.");
        return R3StayFees.Cleaning(new DateOnly(2026, 6, 30), nights);
    }

    public static int Summer(int nights)
    {
        Spec.Requires(nights >= 2 && nights <= 1000, "A stay of two nights or more.");
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "The second version's bound.");
        return R3StayFees.Cleaning(new DateOnly(2026, 7, 1), nights);
    }

    public static int AnyDay(int day, int nights)
    {
        Spec.Requires(day >= 739616 && day <= 800000, "On or after 2026-01-01.");
        Spec.Requires(nights >= 2 && nights <= 1000, "Meets every version.");
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "Every version gives at most 100.");
        return R3StayFees.Cleaning(DateOnly.FromDayNumber(day), nights);
    }
}
