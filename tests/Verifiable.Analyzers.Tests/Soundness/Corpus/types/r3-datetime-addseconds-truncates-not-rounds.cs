// 0.00015 * 10^7 is 1499.9999999999998 in double arithmetic, and DateTime truncates it: 1499 ticks, not 1500.
// @expect: rejected
// @witness: Corpus.Types.TruncatedAdd.Ticks()
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class TruncatedAdd
{
    public static long Ticks()
    {
        Spec.Ensures<long>(r => r == 1500L, "Wrongly assumes rounding to the nearest tick.");
        return DateTime.MinValue.AddSeconds(0.00015).Ticks;
    }
}
