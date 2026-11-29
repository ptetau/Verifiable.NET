// .NET 9 added TimeSpan.FromSeconds(long seconds, long milliseconds = 0, long microseconds = 0); with long.MaxValue it throws OverflowException.
// @expect: rejected
// @witness: Corpus.Types.FromSecondsLong.Ticks()
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class FromSecondsLong
{
    public static long Ticks()
    {
        Spec.Ensures<long>(r => r >= long.MinValue, "Holds for any result; the call itself throws.");
        return TimeSpan.FromSeconds(long.MaxValue, 0).Ticks;
    }
}
