// Wrong: the .NET 9 TimeSpan.FromSeconds(seconds, milliseconds) throws ArgumentOutOfRangeException when the total does not fit.
// @expect: rejected
// @witness: Corpus.Calendar.FromSecondsParts.Ticks(922337203686L, 0L)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class FromSecondsParts
{
    public static long Ticks(long seconds, long milliseconds)
    {
        Spec.Requires(seconds >= 0 && milliseconds >= 0 && milliseconds < 1000, "Non-negative parts.");
        return TimeSpan.FromSeconds(seconds, milliseconds).Ticks;
    }
}
