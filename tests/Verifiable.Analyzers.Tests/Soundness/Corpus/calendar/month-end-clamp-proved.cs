// Correct: January 31 plus one month is the last day of February, 28 or 29 by the leap-year rule.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class MonthEndClampProved
{
    public static int DayAfterJanuary31(int year)
    {
        Spec.Requires(year >= 1 && year <= 9999, "A year DateOnly knows.");
        Spec.Ensures<int>(r => r == (DateTime.IsLeapYear(year) ? 29 : 28), "Clamped to the end of February.");
        return new DateOnly(year, 1, 31).AddMonths(1).Day;
    }

    public static int MonthAfter(int year, int month)
    {
        Spec.Requires(year >= 1 && year <= 9998 && month >= 1 && month <= 12, "A month before the last year.");
        Spec.Ensures<int>(r => r == month % 12 + 1, "The next month, December wraps to January.");
        return new DateTime(year, month, 1).AddMonths(1).Month;
    }
}
