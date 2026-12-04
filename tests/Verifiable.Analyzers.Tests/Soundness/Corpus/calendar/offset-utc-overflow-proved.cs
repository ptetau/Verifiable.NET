// Correct: a clock time at least 14 hours from both ends of the range has a UTC time in range for every whole-hour offset.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class OffsetUtcProved
{
    public static long Make(long ticks, int hours)
    {
        Spec.Requires(ticks >= 504000000000L && ticks <= 3155378975999999999L - 504000000000L && hours >= -14 && hours <= 14, "Away from the ends.");
        Spec.Ensures<long>(r => r == ticks - hours * 36000000000L, "UTC is the clock time minus the offset.");
        return new DateTimeOffset(ticks, TimeSpan.FromHours(hours)).UtcTicks;
    }

    public static int UtcYear(int minute)
    {
        Spec.Requires(minute >= 0 && minute < 60, "A minute.");
        Spec.Ensures<int>(r => r == 2021, "23:xx on 2020-12-31 at -02:00 is in 2021 in UTC.");
        return new DateTimeOffset(2020, 12, 31, 23, minute, 0, TimeSpan.FromHours(-2)).UtcDateTime.Year;
    }

    public static int ClockYear(int year)
    {
        Spec.Requires(year >= 1 && year <= 9998, "Not the last year.");
        Spec.Ensures<int>(r => r == year, "The clock time's year is the one it was built with.");
        return new DateTimeOffset(year, 12, 31, 23, 0, 0, TimeSpan.FromHours(-2)).Year;
    }
}
