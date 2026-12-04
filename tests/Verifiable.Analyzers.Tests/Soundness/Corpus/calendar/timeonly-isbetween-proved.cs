// Correct: an overnight window (start after end) wraps around midnight: start included, end excluded.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class IsBetweenProved
{
    public static bool OnNightShift(int hour, int minute)
    {
        Spec.Requires(hour >= 0 && hour < 24 && minute >= 0 && minute < 60, "A time of day.");
        Spec.Ensures<bool>(r => r == (hour >= 22 || hour < 6), "22:00 up to, not including, 06:00.");
        return new TimeOnly(hour, minute).IsBetween(new TimeOnly(22, 0), new TimeOnly(6, 0));
    }

    public static bool OnDayShift(int hour, int minute)
    {
        Spec.Requires(hour >= 0 && hour < 24 && minute >= 0 && minute < 60, "A time of day.");
        Spec.Ensures<bool>(r => r == (hour >= 8 && hour < 17), "08:00 up to, not including, 17:00.");
        return new TimeOnly(hour, minute).IsBetween(new TimeOnly(8, 0), new TimeOnly(17, 0));
    }
}
