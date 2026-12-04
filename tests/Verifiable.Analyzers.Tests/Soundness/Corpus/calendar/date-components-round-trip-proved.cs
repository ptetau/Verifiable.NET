// Correct: a date built from a valid year, month and day reads them back, and its day of the year is in 1..366.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class DateRoundTripProved
{
    public static bool Parts(int year, int month, int day)
    {
        Spec.Requires(year >= 1 && year <= 9999 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month), "A valid date.");
        Spec.Ensures<bool>(r => r, "The parts come back.");
        var d = new DateOnly(year, month, day);
        return d.Year == year && d.Month == month && d.Day == day && d.DayOfYear >= 1 && d.DayOfYear <= 366;
    }

    public static int Seconds(int hour, int minute, int second)
    {
        Spec.Requires(hour >= 0 && hour < 24 && minute >= 0 && minute < 60 && second >= 0 && second < 60, "A valid time.");
        Spec.Ensures<int>(r => r == hour * 3600 + minute * 60 + second, "Seconds since midnight.");
        var t = new DateTime(2000, 2, 29, hour, minute, second);
        return t.Hour * 3600 + t.Minute * 60 + t.Second;
    }
}
