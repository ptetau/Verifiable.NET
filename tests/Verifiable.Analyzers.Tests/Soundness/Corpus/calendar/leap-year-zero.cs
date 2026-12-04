// Wrong: DateTime.IsLeapYear throws ArgumentOutOfRangeException for year 0 (the calendar starts at year 1).
// @expect: rejected
// @witness: Corpus.Calendar.LeapYearZero.IsLeap(0)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class LeapYearZero
{
    public static bool IsLeap(int year)
    {
        Spec.Requires(year >= 0 && year <= 9999, "Allows year 0.");
        return DateTime.IsLeapYear(year);
    }
}
