// Wrong: FromUnixTimeSeconds throws ArgumentOutOfRangeException past 9999-12-31T23:59:59Z (253402300799 seconds).
// @expect: rejected
// @witness: Corpus.Calendar.UnixTimeRange.From(253402300800L)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class UnixTimeRange
{
    public static long From(long seconds)
    {
        Spec.Requires(seconds >= 0, "After 1970.");
        return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcTicks;
    }
}
