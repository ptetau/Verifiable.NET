// Wrong: a second of 60 (a leap second) throws ArgumentOutOfRangeException, except on Windows with leap seconds turned on.
// @expect: rejected
// @witness: Corpus.Calendar.DateTimeSecond60.Make(60)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class DateTimeSecond60
{
    public static long Make(int second)
    {
        Spec.Requires(second >= 0 && second <= 60, "Allows a leap second.");
        return new DateTime(2016, 12, 31, 23, 59, second).Ticks;
    }
}
