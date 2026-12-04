// Correct: the Gregorian leap-year rule, century years included (1900 is not a leap year, 2000 is).
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class LeapCenturyProved
{
    public static bool IsLeap(int year)
    {
        Spec.Requires(year >= 1 && year <= 9999, "A year DateTime knows.");
        Spec.Ensures<bool>(r => r == (year % 4 == 0 && (year % 100 != 0 || year % 400 == 0)), "Every fourth year, except centuries not divisible by 400.");
        return DateTime.IsLeapYear(year);
    }

    public static int FebruaryLength(int year)
    {
        Spec.Requires(year >= 1 && year <= 9999, "A year DateTime knows.");
        Spec.Ensures<int>(r => r == (DateTime.IsLeapYear(year) ? 29 : 28), "February has 29 days in a leap year.");
        return DateTime.DaysInMonth(year, 2);
    }
}
