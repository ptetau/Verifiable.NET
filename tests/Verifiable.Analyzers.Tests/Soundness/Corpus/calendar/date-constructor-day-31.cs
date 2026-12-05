// Wrong: "day <= 31" is not enough: new DateOnly(2021, 2, 29) throws ArgumentOutOfRangeException.
// @expect: rejected
// @witness: Corpus.Calendar.DateCtorDay31.Make(2021, 2, 29)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class DateCtorDay31
{
    public static int Make(int year, int month, int day)
    {
        Spec.Requires(year >= 1 && year <= 9999 && month >= 1 && month <= 12 && day >= 1 && day <= 31, "Each part in its widest range.");
        return new DateOnly(year, month, day).DayNumber;
    }
}
