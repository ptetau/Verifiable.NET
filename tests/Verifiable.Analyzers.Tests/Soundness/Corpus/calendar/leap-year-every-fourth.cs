// Wrong: "every fourth year is a leap year" forgets the century rule; 1900 is divisible by 4 but has a 28-day February.
// @expect: rejected
// @witness: Corpus.Calendar.LeapEveryFourth.FebruaryLength(1900)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class LeapEveryFourth
{
    public static int FebruaryLength(int year)
    {
        Spec.Requires(year >= 1 && year <= 9999, "A year DateTime knows.");
        Spec.Ensures<int>(r => r == (year % 4 == 0 ? 29 : 28), "Claims every fourth year is a leap year.");
        return DateTime.DaysInMonth(year, 2);
    }
}
