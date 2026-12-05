// Wrong: the UTC time of a DateTimeOffset is the clock time minus the offset; at tick 0 with offset +01:00 it is before DateTime.MinValue, so the constructor throws.
// @expect: rejected
// @witness: Corpus.Calendar.OffsetUtcOverflow.Make(0, 1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class OffsetUtcOverflow
{
    public static long Make(long ticks, int hours)
    {
        Spec.Requires(ticks >= 0 && ticks <= 3155378975999999999L && hours >= -14 && hours <= 14, "A clock time and an offset in range.");
        return new DateTimeOffset(ticks, TimeSpan.FromHours(hours)).UtcTicks;
    }
}
