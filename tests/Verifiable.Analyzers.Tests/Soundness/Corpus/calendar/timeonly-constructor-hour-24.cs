// Wrong: TimeOnly has no 24:00; new TimeOnly(24, 0) throws ArgumentOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Calendar.TimeOnlyHour24.Make(24)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class TimeOnlyHour24
{
    public static long Make(int hour)
    {
        Spec.Requires(hour >= 0 && hour <= 24, "Allows 24:00.");
        return new TimeOnly(hour, 0).Ticks;
    }
}
