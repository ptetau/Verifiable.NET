// Correct: an age computed from the year, less one before the birthday, is never negative for a birth on or before today.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calendar;

[Verifiable]
public static class AgeProved
{
    public static int Age(int birthYear, int birthMonth, int birthDay, int year, int month, int day)
    {
        Spec.Requires(birthYear >= 1 && birthYear <= 9999 && birthMonth >= 1 && birthMonth <= 12 && birthDay >= 1 && birthDay <= DateTime.DaysInMonth(birthYear, birthMonth), "A valid birth date.");
        Spec.Requires(year >= 1 && year <= 9999 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month), "A valid date.");
        Spec.Requires(birthYear < year || (birthYear == year && (birthMonth < month || (birthMonth == month && birthDay <= day))), "Born on or before it.");
        Spec.Ensures<int>(r => r >= 0, "Never negative.");
        var birth = new DateOnly(birthYear, birthMonth, birthDay);
        var today = new DateOnly(year, month, day);
        var age = today.Year - birth.Year;
        return today < birth.AddYears(age) ? age - 1 : age;
    }
}
