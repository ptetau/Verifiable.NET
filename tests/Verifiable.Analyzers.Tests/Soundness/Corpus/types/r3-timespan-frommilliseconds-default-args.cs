// Correct: on .NET 9+ FromMilliseconds(5) binds to (long, long = 0); the result is still 50000 ticks.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class FromMsDefault
{
    public static long Ticks(int ms)
    {
        Spec.Requires(ms >= 0 && ms <= 1000, "A small count.");
        Spec.Ensures<long>(r => r == ms * 10000L, "Ten thousand ticks per millisecond.");
        return TimeSpan.FromMilliseconds(ms).Ticks;
    }
}
