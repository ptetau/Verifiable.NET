// Wrong: adding a month keeps the day only when the next month is long enough; January 31 + 1 month is February 28.
// @expect: rejected
// @witness: Corpus.Calendar.MonthEndClamp.DayAfter(2021, 1, 31)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class MonthEndClamp
{
    public static int DayAfter(int year, int month, int day)
    {
        Spec.Requires(year >= 1 && year <= 9998 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month), "A valid date before the last year.");
        Spec.Ensures<int>(r => r == day, "Claims the day of the month never changes.");
        return new DateOnly(year, month, day).AddMonths(1).Day;
    }
}
