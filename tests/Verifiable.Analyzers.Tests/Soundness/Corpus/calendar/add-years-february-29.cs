// Wrong: February 29 plus one year is February 28, so adding a year and taking it away does not give the same day back.
// @expect: rejected
// @witness: Corpus.Calendar.AddYearsFeb29.RoundTrip(2020, 2, 29)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class AddYearsFeb29
{
    public static bool RoundTrip(int year, int month, int day)
    {
        Spec.Requires(year >= 1 && year <= 9998 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month), "A valid date before the last year.");
        Spec.Ensures<bool>(r => r, "Claims AddYears(1).AddYears(-1) is the identity.");
        var d = new DateOnly(year, month, day);
        return d.AddYears(1).AddYears(-1) == d;
    }
}
