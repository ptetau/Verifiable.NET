using System;
using System.Globalization;
using System.Numerics;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

internal enum CalendarTypeKind
{
    None = 0,
    DateOnly,
    DateTime,
    DateTimeOffset,
    TimeSpan,
    TimeOnly
}

internal static class CalendarArithmetic
{
    public const int DateOnlyMinDayNumber = 0;          // 0001-01-01
    public const int DateOnlyMaxDayNumber = 3652058;    // 9999-12-31

    public const long TicksPerMillisecond = 10_000L;
    public const long TicksPerSecond = 10_000_000L;
    public const long TicksPerMinute = 600_000_000L;
    public const long TicksPerHour = 36_000_000_000L;
    public const long TicksPerDay = 864_000_000_000L;

    public const long DateTimeMinTicks = 0L;
    public const long DateTimeMaxTicks = 3_155_378_975_999_999_999L; // 9999-12-31 23:59:59.9999999
    public const long UnixEpochTicks = 621_355_968_000_000_000L;     // 1970-01-01 00:00:00 UTC
    public const long UnixEpochSeconds = 62_135_596_800L;
    public const long UnixEpochMilliseconds = 62_135_596_800_000L;

    public const long TicksPerMicrosecond = 10L;
    public const long TimeOnlyMaxTicks = TicksPerDay - 1;          // 23:59:59.9999999

    public const long MaxOffsetTicks = 14L * TicksPerHour; // +/- 14:00
    public const long UnixSecondsMin = -62_135_596_800L;            // DateTimeOffset.FromUnixTimeSeconds bounds
    public const long UnixSecondsMax = 253_402_300_799L;
    public const long UnixMillisecondsMin = -62_135_596_800_000L;
    public const long UnixMillisecondsMax = 253_402_300_799_999L;

    /// <summary>The bounds of the .NET 9 multi-part <c>TimeSpan.FromX(...)</c> overloads, in microseconds (<c>long.MaxValue / 10</c>).</summary>
    public const long TimeSpanMaxMicroseconds = long.MaxValue / TicksPerMicrosecond;
    public const long TimeSpanMinMicroseconds = long.MinValue / TicksPerMicrosecond;
    public const long TimeSpanMinTicks = long.MinValue;
    public const long TimeSpanMaxTicks = long.MaxValue;

    // System.MidpointRounding values
    public const int MidpointToEven = 0;
    public const int MidpointAwayFromZero = 1;
    public const int MidpointToZero = 2;
    public const int MidpointToNegativeInfinity = 3;
    public const int MidpointToPositiveInfinity = 4;

    private static readonly int[] DaysToMonth365 = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365];
    private static readonly int[] DaysToMonth366 = [0, 31, 60, 91, 121, 152, 182, 213, 244, 274, 305, 335, 366];

    public static CalendarTypeKind Classify(ITypeSymbol? type)
    {
        if (type is null) return CalendarTypeKind.None;
        // Only .NET's own calendar types (#250): any assembly may declare a type named System.DateTime.
        return Verifiable.Shared.CheckedCodeRules.FrameworkName(type) switch
        {
            "System.DateOnly" => CalendarTypeKind.DateOnly,
            "System.DateTime" => CalendarTypeKind.DateTime,
            "System.DateTimeOffset" => CalendarTypeKind.DateTimeOffset,
            "System.TimeSpan" => CalendarTypeKind.TimeSpan,
            "System.TimeOnly" => CalendarTypeKind.TimeOnly,
            _ => CalendarTypeKind.None
        };
    }

    /// <summary>
    /// The ticks .NET computes for a constant count of units. <c>DateTime.AddX(double)</c> (and so
    /// <c>DateTimeOffset.AddX</c>) adds the whole part exactly and truncates the product of the fraction;
    /// <c>TimeSpan.FromX(double)</c> truncates the product of the whole value. The two can differ by a tick, for
    /// example 0.00015 seconds. Checked against .NET 8, 9 and 10. Returns false for a value that would throw or that
    /// is too large to model.
    /// </summary>
    public static bool TryConstantTicks(double value, long ticksPerUnit, bool dateTimeAdd, out long ticks)
    {
        ticks = 0;
        if (double.IsNaN(value) || double.IsInfinity(value)) return false;

        const double Limit = 9.0e18;
        if (Math.Abs(value) * ticksPerUnit >= Limit) return false;

        if (!dateTimeAdd)
        {
            ticks = (long)(value * ticksPerUnit);
            return true;
        }

        // DateTime.AddUnits throws when |value| exceeds the largest whole count of units.
        if (Math.Abs(value) > DateTimeMaxTicks / ticksPerUnit) return false;

        var whole = Math.Truncate(value);
        var fraction = value - whole;
        ticks = (long)whole * ticksPerUnit + (long)(fraction * ticksPerUnit);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="method"/> is a method of <c>DateOnly</c>, <c>DateTime</c>, <c>DateTimeOffset</c> or
    /// <c>TimeSpan</c> that the manifest lists for verified code (#131): not by name any more, so an overload the calendar
    /// model does not cover (<c>DateTime.Equals(object)</c>, <c>TimeSpan.FromDays(int, int, ...)</c>) is not trusted. The
    /// argument gates (an integral or constant offset) are the lowerer's to check.
    /// </summary>
    public static bool IsTrustedCalendarMethod(IMethodSymbol method) =>
        Classify(method.ContainingType) != CalendarTypeKind.None &&
        !VerifiableSymbolHelpers.IsNondeterministicMember(method, out _) &&
        Bcl.BclTrust.IsFrameworkMember(method) && Bcl.BclTrust.IsListed(method, Bcl.BclUse.Code);

    /// <summary>
    /// The proleptic Gregorian calendar over day numbers (days since 0001-01-01, as <c>DateOnly.DayNumber</c>), as SMT macros.
    /// <c>ver-cal-year</c> is the algorithm of .NET's <c>DateTime.GetDate</c> (400-, 100-, 4- and 1-year cycles); the month and
    /// day come from the day of the year. Every function is exact integer arithmetic with division by constants. The
    /// translation-validation suite (<c>TranslationValidationCalendarProperties</c>) checks them against the CLR.
    /// </summary>
    public static readonly string[] GregorianFunctions =
    [
        "(define-fun ver-cal-leap ((y Int)) Bool (and (= (mod y 4) 0) (or (not (= (mod y 100) 0)) (= (mod y 400) 0))))",
        "(define-fun ver-cal-leap01 ((y Int)) Int (ite (ver-cal-leap y) 1 0))",
        // Days from 0001-01-01 to January 1 of year y (y >= 1).
        "(define-fun ver-cal-days-before-year ((y Int)) Int (+ (* 365 (- y 1)) (div (- y 1) 4) (- (div (- y 1) 100)) (div (- y 1) 400)))",
        // Days of the year before month m (1..12); l is 1 in a leap year.
        "(define-fun ver-cal-days-before-month ((m Int) (l Int)) Int (ite (<= m 1) 0 (ite (= m 2) 31 (+ l (ite (= m 3) 59 (ite (= m 4) 90 (ite (= m 5) 120 (ite (= m 6) 151 (ite (= m 7) 181 (ite (= m 8) 212 (ite (= m 9) 243 (ite (= m 10) 273 (ite (= m 11) 304 334)))))))))))))",
        "(define-fun ver-cal-days-in-month ((y Int) (m Int)) Int (ite (= m 2) (ite (ver-cal-leap y) 29 28) (ite (or (= m 4) (= m 6) (= m 9) (= m 11)) 30 31)))",
        "(define-fun ver-cal-day-number ((y Int) (m Int) (d Int)) Int (+ (ver-cal-days-before-year y) (ver-cal-days-before-month m (ver-cal-leap01 y)) (- d 1)))",
        "(define-fun ver-cal-year ((n Int)) Int (let ((r400 (mod n 146097))) (let ((y100 (ite (= (div r400 36524) 4) 3 (div r400 36524)))) (let ((r100 (- r400 (* 36524 y100)))) (let ((r4 (mod r100 1461))) (let ((y1 (ite (= (div r4 365) 4) 3 (div r4 365)))) (+ (* 400 (div n 146097)) (* 100 y100) (* 4 (div r100 1461)) y1 1)))))))",
        // The month (1..12) of the 0-based day of the year doy; l is 1 in a leap year.
        "(define-fun ver-cal-month-of ((doy Int) (l Int)) Int (ite (< doy 31) 1 (ite (< doy (+ 59 l)) 2 (ite (< doy (+ 90 l)) 3 (ite (< doy (+ 120 l)) 4 (ite (< doy (+ 151 l)) 5 (ite (< doy (+ 181 l)) 6 (ite (< doy (+ 212 l)) 7 (ite (< doy (+ 243 l)) 8 (ite (< doy (+ 273 l)) 9 (ite (< doy (+ 304 l)) 10 (ite (< doy (+ 334 l)) 11 12))))))))))))",
        "(define-fun ver-cal-day-of-year0 ((n Int)) Int (- n (ver-cal-days-before-year (ver-cal-year n))))",
        "(define-fun ver-cal-month ((n Int)) Int (let ((y (ver-cal-year n))) (ver-cal-month-of (- n (ver-cal-days-before-year y)) (ver-cal-leap01 y))))",
        "(define-fun ver-cal-day ((n Int)) Int (let ((y (ver-cal-year n))) (let ((doy (- n (ver-cal-days-before-year y))) (l (ver-cal-leap01 y))) (+ (- doy (ver-cal-days-before-month (ver-cal-month-of doy l) l)) 1))))",
        // AddMonths(k) on day n: the month index 12 * year + (month - 1) + k, split back with floor division (as .NET does
        // for a negative index too), and the day clamped to the length of the new month. The year must be 1..9999.
        "(define-fun ver-cal-add-months-index ((n Int) (k Int)) Int (+ (* 12 (ver-cal-year n)) (- (ver-cal-month n) 1) k))",
        "(define-fun ver-cal-add-months-year ((n Int) (k Int)) Int (div (ver-cal-add-months-index n k) 12))",
        "(define-fun ver-cal-add-months ((n Int) (k Int)) Int (let ((i (ver-cal-add-months-index n k)) (d (ver-cal-day n))) (let ((y (div i 12)) (m (+ (mod i 12) 1))) (let ((dim (ver-cal-days-in-month y m))) (ver-cal-day-number y m (ite (< dim d) dim d))))))",
        // AddYears(k) on day n: the same month, February 29 becomes 28 in a common year.
        "(define-fun ver-cal-add-years ((n Int) (k Int)) Int (let ((y (+ (ver-cal-year n) k)) (m (ver-cal-month n)) (d (ver-cal-day n))) (let ((dim (ver-cal-days-in-month y m))) (ver-cal-day-number y m (ite (< dim d) dim d)))))",
        // The year, month and day of a day number as functions the lowerer ties to each day number it reads them of
        // (DateDecompositionAxiom): Z3 decides those ties far more easily than the division chain of ver-cal-year. Inside a
        // quantifier the macros above are used instead.
        "(declare-fun ver-cal-y (Int) Int)",
        "(declare-fun ver-cal-m (Int) Int)",
        "(declare-fun ver-cal-d (Int) Int)",
        // A tick count split into the day and the time of day, and a time of day split into its parts, tied the same way
        // (TicksDecompositionAxiom, TimeOfDayDecompositionAxiom): linear ties, where division by 36000000000 and the like
        // costs the solver tens of millions of steps.
        "(declare-fun ver-ticks-day (Int) Int)",
        "(declare-fun ver-ticks-tod (Int) Int)",
        "(declare-fun ver-time-h (Int) Int)",
        "(declare-fun ver-time-mi (Int) Int)",
        "(declare-fun ver-time-s (Int) Int)",
        "(declare-fun ver-time-ms (Int) Int)",
        "(declare-fun ver-time-us (Int) Int)",
        "(declare-fun ver-time-t (Int) Int)",
    ];

    /// <summary>For a non-negative tick count t: t = day * TicksPerDay + tod with tod in 0..TicksPerDay-1 (the day and time of day are unique).</summary>
    public static string TicksDecompositionAxiom(string t) =>
        $"(=> (<= 0 {t}) (and (<= 0 (ver-ticks-tod {t})) (< (ver-ticks-tod {t}) {TicksPerDay}) (= {t} (+ (* (ver-ticks-day {t}) {TicksPerDay}) (ver-ticks-tod {t})))))";

    /// <summary>
    /// For a time of day x in 0..TicksPerDay-1: x = h * TicksPerHour + mi * TicksPerMinute + s * TicksPerSecond + ms * TicksPerMillisecond
    /// + us * 10 + t with each part in its range (a mixed-radix number, so the parts are unique).
    /// </summary>
    public static string TimeOfDayDecompositionAxiom(string x) =>
        $"(=> (and (<= 0 {x}) (< {x} {TicksPerDay})) (and (<= 0 (ver-time-h {x})) (< (ver-time-h {x}) 24) (<= 0 (ver-time-mi {x})) (< (ver-time-mi {x}) 60) " +
        $"(<= 0 (ver-time-s {x})) (< (ver-time-s {x}) 60) (<= 0 (ver-time-ms {x})) (< (ver-time-ms {x}) 1000) (<= 0 (ver-time-us {x})) (< (ver-time-us {x}) 1000) " +
        $"(<= 0 (ver-time-t {x})) (< (ver-time-t {x}) 10) (= {x} (+ (* (ver-time-h {x}) {TicksPerHour}) (* (ver-time-mi {x}) {TicksPerMinute}) (* (ver-time-s {x}) {TicksPerSecond}) " +
        $"(* (ver-time-ms {x}) {TicksPerMillisecond}) (* (ver-time-us {x}) {TicksPerMicrosecond}) (ver-time-t {x})))))";

    /// <summary>
    /// The tie of <c>ver-cal-y</c>, <c>ver-cal-m</c> and <c>ver-cal-d</c> to the day number <paramref name="n"/>: for a day number
    /// in the DateOnly range they are the unique valid date whose day number is n (the bracket by the start of the year and the
    /// next one makes the year's uniqueness easy for the solver). Outside the range they are unconstrained.
    /// </summary>
    public static string DateDecompositionAxiom(string n) =>
        $"(=> (and (<= 0 {n}) (<= {n} {DateOnlyMaxDayNumber})) (and (<= 1 (ver-cal-y {n})) (<= (ver-cal-y {n}) 9999) (<= 1 (ver-cal-m {n})) (<= (ver-cal-m {n}) 12) " +
        $"(<= 1 (ver-cal-d {n})) (<= (ver-cal-d {n}) (ver-cal-days-in-month (ver-cal-y {n}) (ver-cal-m {n}))) (= {n} (ver-cal-day-number (ver-cal-y {n}) (ver-cal-m {n}) (ver-cal-d {n}))) " +
        $"(<= (ver-cal-days-before-year (ver-cal-y {n})) {n}) (< {n} (ver-cal-days-before-year (+ (ver-cal-y {n}) 1)))))";

    /// <summary>
    /// The largest integer count n for which the double product <c>(double)n * ticksPerUnit</c> is exact and fits in a long: n
    /// times the odd part of <paramref name="ticksPerUnit"/> must fit in 53 bits (the power of two only moves the exponent).
    /// </summary>
    public static long ExactProductLimit(long ticksPerUnit)
    {
        var odd = ticksPerUnit;
        while (odd % 2 == 0)
        {
            odd /= 2;
        }

        return Math.Min((1L << 53) / odd, long.MaxValue / ticksPerUnit);
    }

    public static bool TryComputeDayNumber(int year, int month, int day, out int dayNumber)
    {
        dayNumber = 0;
        if (year < 1 || year > 9999 || month < 1 || month > 12)
        {
            return false;
        }

        var isLeap = (year % 4 == 0 && year % 100 != 0) || (year % 400 == 0);
        var table = isLeap ? DaysToMonth366 : DaysToMonth365;
        var daysInMonth = table[month] - table[month - 1];
        if (day < 1 || day > daysInMonth)
        {
            return false;
        }

        var y = year - 1;
        dayNumber = y * 365 + y / 4 - y / 100 + y / 400 + table[month - 1] + (day - 1);
        return true;
    }

    public static string FormatBigInt(BigInteger value)
    {
        if (value < 0)
        {
            return $"(- {BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture)})";
        }
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatLongInt(long value)
    {
        if (value == long.MinValue) return "(- 9223372036854775808)";
        return value < 0
            ? $"(- {(-value).ToString(CultureInfo.InvariantCulture)})"
            : value.ToString(CultureInfo.InvariantCulture);
    }
}
