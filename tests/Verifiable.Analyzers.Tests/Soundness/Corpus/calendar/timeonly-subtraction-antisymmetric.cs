// Wrong: TimeOnly subtraction goes forward around the clock (always 0 to a day), so a - b is not -(b - a): 01:00 - 02:00 is 23 hours.
// @expect: rejected
// @witness: Corpus.Calendar.TimeOnlyMinus.Antisymmetric(1, 2)
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class TimeOnlyMinus
{
    public static bool Antisymmetric(int h1, int h2)
    {
        Spec.Requires(h1 >= 0 && h1 < 24 && h2 >= 0 && h2 < 24, "Hours of the day.");
        Spec.Ensures<bool>(r => r, "Claims subtraction is antisymmetric.");
        var a = new TimeOnly(h1, 0);
        var b = new TimeOnly(h2, 0);
        return a - b == -(b - a);
    }
}
