// On 2026-07-01 the second version is in force, so a caller that claims the first version's fee is wrong.
// @expect: rejected
// @witness: Corpus.Dated.R3SwitchCaller.FirstDayOfV2()
using System;
using Verifiable.Contracts;

namespace Corpus.Dated;

[Verifiable]
public static partial class R3SwitchFees
{
    [EffectiveFrom("2026-01-01", Rule = "Deposit")]
    public static int DepositV1(int guests)
    {
        Spec.Requires(guests >= 1 && guests <= 20, "A party.");
        Spec.Ensures<int>(r => r == 50 * guests, "Fifty a guest.");
        return 50 * guests;
    }

    [EffectiveFrom("2026-07-01", Rule = "Deposit")]
    public static int DepositV2(int guests)
    {
        Spec.Requires(guests >= 1 && guests <= 20, "A party.");
        Spec.Ensures<int>(r => r == 60 * guests, "Sixty a guest.");
        return 60 * guests;
    }
}

[Verifiable]
public static class R3SwitchCaller
{
    public static int FirstDayOfV2()
    {
        Spec.Ensures<int>(r => r == 100, "Claims the first version still applies.");
        return R3SwitchFees.Deposit(new DateOnly(2026, 7, 1), 2);
    }
}
