# Dates and times

`DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset` and `TimeSpan` are modelled as pure values. Reading the clock is not.

- [Pass the time in](#pass-the-time-in)
- [What is modelled](#what-is-modelled)
- [Constructors and their ranges](#constructors-and-their-ranges)
- [`TimeOnly`](#timeonly)
- [`DateTimeOffset`](#datetimeoffset)
- [`TimeSpan`](#timespan)
- [`DateTime` has no `Kind`](#datetime-has-no-kind)
- [What is refused](#what-is-refused)

The complete member list is in [Framework members](../framework-members.md#dateonly). For parsing and formatting see [Strings](strings.md#parsing-with-the-invariant-culture). For rules that change on a date see [Rules that change over time](changing-rules.md).

## Pass the time in

`DateTime.Now`, `UtcNow` and `Today` are `VER004` in verified code. A proof must hold every time, and the clock gives a different answer on each run. Read the clock in the shell and pass the value in:

```csharp
[Verifiable]
public static class Loans
{
    public static DateOnly DueDate(DateOnly borrowedOn, int loanDays)
    {
        Spec.Requires(loanDays >= 1 && loanDays <= 60, "A loan lasts 1 to 60 days.");
        Spec.Requires(borrowedOn.Year <= 9000, "Dates stay far from the end of the calendar.");
        Spec.Ensures<DateOnly>(r => r > borrowedOn, "A due date is after the day of borrowing.");

        return borrowedOn.AddDays(loanDays);
    }
}
```

The second precondition is there because `AddDays` throws when the result leaves the calendar. The prover checks every date operation for its range.

## What is modelled

| Area | Members |
| --- | --- |
| Arithmetic | `AddDays`, `AddHours`, `AddMinutes`, `AddSeconds`, `AddMilliseconds`, `AddTicks`, `AddMonths`, `AddYears`, subtraction, comparisons. Each has a calendar-range or overflow check. |
| Day counts | `DayNumber`, `DayOfWeek`. |
| Gregorian parts | `Year`, `Month`, `Day`, `DayOfYear` of `DateOnly`, `DateTime` and `DateTimeOffset`; `Hour`, `Minute`, `Second`, `Millisecond`, `Microsecond`, `Nanosecond` of the last two. |
| Totals | `TotalSeconds`, `TotalHours`, `TotalDays` and the other `TimeSpan` totals. |
| Calendar helpers | `DateTime.IsLeapYear(y)` (year in 1..9999), `DateTime.DaysInMonth(y, m)` (year in 1..9999, month in 1..12). |
| Conversions | `DateOnly.FromDateTime`, `DateOnly.ToDateTime(TimeOnly)`, `DateTimeOffset.UtcDateTime`, `DateTimeOffset.DateTime` (the clock time), `ToOffset`, `FromUnixTimeSeconds`, `FromUnixTimeMilliseconds`. |
| Equality and ordering | `==`, `<`, `CompareTo`, `Equals`. `Equals(object)` and `CompareTo(object)` are modelled for a boxed value of the same type or `null`. A boxed value of another type is never equal. `CompareTo` with another type throws, so it is `VER101`. |

Details:

- **The calendar is the proleptic Gregorian calendar.** 1900 is not a leap year; 2000 is.
- **`AddMonths` and `AddYears` clamp the day to the new month.** January 31 plus a month is February 28 or 29. February 29 plus a year is February 28. They must keep the year in 1..9999.
- **A constant fractional count** (`AddSeconds(0.00015)`) is turned into ticks with the same double arithmetic .NET uses. `DateTime.AddX` and `TimeSpan.FromX` differ by up to a tick, and both truncate. A count that is not a constant must be integral: a `double` count that is neither a constant nor an integer value is refused.
- **A `DateTimeOffset`'s parts** are those of its clock time (`DateTime`), not of `UtcDateTime`.

## Constructors and their ranges

| Constructor | |
| --- | --- |
| `DateOnly(y, m, d)` | |
| `DateTime(ticks)`, `DateTime(y, m, d[, h, min, s[, ms]])` | |
| `TimeOnly(ticks)`, `TimeOnly(h, min[, s[, ms[, us]]])` | |
| `DateTimeOffset(ticks, offset)`, `DateTimeOffset(y, m, d, h, min, s, offset)` | |
| `TimeSpan(ticks)`, `TimeSpan(h, m, s)`, `TimeSpan(d, h, m, s)` | |

The date constructors take any argument values, and each range is an obligation (`ArgumentOutOfRangeException`):

- the year is 1..9999, the month 1..12, the day within the month;
- the hour is 0..23, the minute and second 0..59;
- a second of 60 is refused too: .NET accepts it only on Windows with leap seconds turned on.

Named arguments bind by name: `new DateOnly(year: 2024, day: 1, month: 2)` is 1 February.

## `TimeOnly`

`TimeOnly` is a time of day in ticks: 0 to one day less a tick.

- Modelled: its constructors, `MinValue`, `MaxValue`, `Ticks`, `Hour` to `Nanosecond`, `Add`, `AddHours` and `AddMinutes` (they wrap around midnight), `IsBetween`, `FromTimeSpan`, `ToTimeSpan`, `FromDateTime`, `CompareTo` and `-`.
- `IsBetween` includes the start and excludes the end. It wraps when the start is after the end.
- `-` is always 0 to one day: `01:00 - 02:00` is 23 hours.
- `AddHours(n)` and `AddMinutes(n)` are exact for an integral `n` up to about 250,000 hours or 15,000,000 minutes. Past that .NET's double product rounds, and past the range of a `long` the runtimes differ (.NET 8 on x64 and .NET 9+ give different times). There the result is only known to be some time of day.

## `DateTimeOffset`

A `DateTimeOffset` built from a clock time and an offset (`new DateTimeOffset(ticks, offset)`, `(y, m, d, h, min, s, offset)`, `ToOffset`) needs:

- an offset of whole minutes (`ArgumentException` otherwise);
- an offset within -14:00..+14:00;
- a UTC time (clock time minus offset) in the `DateTime` range.

As a dictionary or `GroupBy` key, two `DateTimeOffset` values at the same instant are one key whatever their offsets. A `DateTimeOffset` key in an `ImmutableDictionary` or `ImmutableHashSet` is `VER101`; key by `UtcTicks`.

## `TimeSpan`

- Modelled beyond the basics: `Microseconds`, `Nanoseconds`, `TotalMicroseconds`, `TotalNanoseconds`, `FromMicroseconds`, `Multiply`, `Divide` (as `*` and `/`).
- `t1 / t2` of two TimeSpans is a `double`: infinity or NaN for a zero divisor.
- The .NET 9 multi-part `FromDays(d, h, min, s, ms, us)`, `FromHours(...)`, `FromMinutes(...)`, `FromSeconds(...)` and `FromMilliseconds(ms, us)` sum their parts exactly and throw `ArgumentOutOfRangeException` when the total is beyond ±`long.MaxValue / 10` microseconds. They exist only in .NET 9 and later, so code built for .NET 8 cannot call them.
- The totals are `double` values. A total of a span that is not a constant can be slow to prove (`VER103`). See [Floating point](numbers.md#floating-point).

## `DateTime` has no `Kind`

The model of `DateTime` has no `Kind`.

- `DateTime` equality and ordering ignore `Kind`, as in .NET.
- Nothing modelled reads it. `ToDateTime` and `DateTimeOffset.DateTime` give `Unspecified`; `UtcDateTime` gives `Utc`.
- The members that depend on `Kind` or on the machine's time zone are refused (below).

## What is refused

| Member | Diagnostic | Why |
| --- | --- | --- |
| `Now`, `UtcNow`, `Today` | `VER004` | They read the clock. |
| `Kind`, `SpecifyKind`, `LocalDateTime`, `ToLocalTime`, `ToUniversalTime` | `VER006` | They depend on `Kind` or the machine's time zone. |
| `new DateTimeOffset(DateTime[, offset])`, and the conversion of a `DateTime` to a `DateTimeOffset` | `VER006` | The same. |
| `DateTime.ToString("O" / "R" / "u")` | `VER006` | They depend on `Kind`. |
| `DateTimeOffset.TryParse` | `VER006` | It can read the clock or the local time zone. |
| The static `Equals(a, b)` of the calendar types; `Equals(object)` with an argument typed `object` | `VER006` | No model. Use `==`. |
| `DateOnly.Deconstruct` and other framework `Deconstruct` methods | `VER101` | No model. Read the parts. |
| `CompareTo(object)` with a value of another type | `VER101` | It throws. |

The calendar model is checked against the CLR on .NET 8, 9, 10 and 11 by the project's own tests.
