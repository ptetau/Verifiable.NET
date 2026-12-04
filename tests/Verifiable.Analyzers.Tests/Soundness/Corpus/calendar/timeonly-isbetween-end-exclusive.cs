// Wrong: TimeOnly.IsBetween excludes the end, so a shift from 22:00 to 06:00 does not include 06:00.
// @expect: rejected
// @witness: Corpus.Calendar.IsBetweenEnd.OnShift(6)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class IsBetweenEnd
{
    public static bool OnShift(int hour)
    {
        Spec.Requires(hour >= 0 && hour < 24, "An hour of the day.");
        Spec.Ensures<bool>(r => r == (hour >= 22 || hour <= 6), "Claims the end is included.");
        return new TimeOnly(hour, 0).IsBetween(new TimeOnly(22, 0), new TimeOnly(6, 0));
    }
}
