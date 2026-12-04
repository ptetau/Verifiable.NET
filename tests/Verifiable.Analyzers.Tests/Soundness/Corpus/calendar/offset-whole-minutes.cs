// Wrong: a DateTimeOffset's offset must be a whole number of minutes; 30 seconds throws ArgumentException.
// @expect: rejected
// @witness: Corpus.Calendar.OffsetWholeMinutes.Make(30)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class OffsetWholeMinutes
{
    public static long Make(int seconds)
    {
        Spec.Requires(seconds >= 0 && seconds <= 3600, "Up to an hour.");
        return new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.FromSeconds(seconds)).UtcTicks;
    }
}
