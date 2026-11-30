// For negative dividends in C#, Math.DivRem's out remainder has the dividend's sign (-7 % 3 == -1, not >= 0).
// @expect: rejected
// @witness: Corpus.Calls.BclDivRemOutNegativeRem.Run(-7, 3)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclDivRemOutNegativeRem
{
    public static int Run(int a, int b)
    {
        Spec.Requires(b > 0, "Positive divisor.");
        Spec.Ensures<int>(r => r >= 0, "False: negative dividend gives negative remainder.");
        _ = Math.DivRem(a, b, out var rem);
        return rem;
    }
}
