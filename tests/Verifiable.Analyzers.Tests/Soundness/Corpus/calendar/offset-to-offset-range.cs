// Wrong: ToOffset keeps the instant and moves the clock time, which can leave the range: MaxValue at +01:00 is past 9999-12-31.
// @expect: rejected
// @witness: Corpus.Calendar.ToOffsetRange.Shift(1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class ToOffsetRange
{
    public static long Shift(int hours)
    {
        Spec.Requires(hours >= -14 && hours <= 14, "A valid offset.");
        return DateTimeOffset.MaxValue.ToOffset(TimeSpan.FromHours(hours)).Ticks;
    }
}
