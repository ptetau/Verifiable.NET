// Correct: AddSeconds(0.0001) is exactly 1000 ticks on .NET 8 to 10 (0.0001 * 10^7 = 1000.0000000000001, truncated).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class SubMillisecondAdd
{
    public static long Ticks()
    {
        Spec.Ensures<long>(r => r == 1000L, "A tenth of a millisecond is 1000 ticks.");
        return DateTime.MinValue.AddSeconds(0.0001).Ticks;
    }
}
