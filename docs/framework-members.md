# Framework members that [Verifiable] code may use

Code marked `[Verifiable]` may call only the .NET members in this list. The prover has a model for each one, or it knows the member is safe to treat as an unknown value of its type. Anything that is not listed is refused with `VER006`, and the message names the member.

For each member the table says:

- **Where**: whether it may be used in code, in specifications (`Spec.Requires`, `Spec.Ensures`), or in both. A few members are unknown values to the prover. They are fine in code, but a specification could not say anything useful about them, so they are refused there.
- **Can throw**: what the member can throw, and what the analyzer then asks you to prove so that it never does. For example, a division asks you to show that the divisor is not zero. "Refused otherwise" means the analyzer does not ask for a proof: it refuses the arguments that would throw.
- **Condition**: what the arguments must look like at the call. If the call does not meet it, the call is refused (`VER006` or `VER101`).

The documentation ID of each member (the form .NET uses in its XML documentation) is kept in a comment in the first column, so you can search for it in this file.

This file is generated from the manifest (`src/Verifiable.Analyzers/Bcl/BclManifest.Data.cs`) by `BclDocsTests`. Do not edit it by hand. A test fails when it is out of date. To update it after a change to the manifest:

```
VERIFIABLE_UPDATE_SNAPSHOTS=1 dotnet test tests/Verifiable.Analyzers.Tests -c Release --filter FullyQualifiedName~BclDocsTests
```

The manifest lists 1369 members.

## System

### Boolean

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(bool)` <!-- M:System.Boolean.Equals(System.Boolean) --> | code and specifications | nothing | none |
| `FalseString` <!-- F:System.Boolean.FalseString --> | code only | nothing | none |
| `GetHashCode()` <!-- M:System.Boolean.GetHashCode --> | code only | nothing | none |
| `ToString()` <!-- M:System.Boolean.ToString --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.Boolean.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrueString` <!-- F:System.Boolean.TrueString --> | code only | nothing | none |
| `TryParse(string, out bool)` <!-- M:System.Boolean.TryParse(System.String,System.Boolean@) --> | code only | nothing | The out argument must be a local variable or discard |
| `new Boolean()` <!-- M:System.Boolean.#ctor --> | code and specifications | nothing | none |

### Byte

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(byte)` <!-- M:System.Byte.Equals(System.Byte) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Byte.GetHashCode --> | code only | nothing | none |
| `ToString()` <!-- M:System.Byte.ToString --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.Byte.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TryParse(string, IFormatProvider, out byte)` <!-- M:System.Byte.TryParse(System.String,System.IFormatProvider,System.Byte@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out byte)` <!-- M:System.Byte.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Byte@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new Byte()` <!-- M:System.Byte.#ctor --> | code and specifications | nothing | none |

### Char

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(char)` <!-- M:System.Char.Equals(System.Char) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Char.GetHashCode --> | code only | nothing | none |
| `IsAscii(char)` <!-- M:System.Char.IsAscii(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiDigit(char)` <!-- M:System.Char.IsAsciiDigit(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiHexDigit(char)` <!-- M:System.Char.IsAsciiHexDigit(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiHexDigitLower(char)` <!-- M:System.Char.IsAsciiHexDigitLower(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiHexDigitUpper(char)` <!-- M:System.Char.IsAsciiHexDigitUpper(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiLetter(char)` <!-- M:System.Char.IsAsciiLetter(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiLetterLower(char)` <!-- M:System.Char.IsAsciiLetterLower(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiLetterOrDigit(char)` <!-- M:System.Char.IsAsciiLetterOrDigit(System.Char) --> | code and specifications | nothing | none |
| `IsAsciiLetterUpper(char)` <!-- M:System.Char.IsAsciiLetterUpper(System.Char) --> | code and specifications | nothing | none |
| `IsBetween(char, char, char)` <!-- M:System.Char.IsBetween(System.Char,System.Char,System.Char) --> | code and specifications | nothing | none |
| `IsDigit(char)` <!-- M:System.Char.IsDigit(System.Char) --> | code and specifications | nothing | none |
| `IsLetter(char)` <!-- M:System.Char.IsLetter(System.Char) --> | code and specifications | nothing | none |
| `IsWhiteSpace(char)` <!-- M:System.Char.IsWhiteSpace(System.Char) --> | code and specifications | nothing | none |
| `ToLowerInvariant(char)` <!-- M:System.Char.ToLowerInvariant(System.Char) --> | code and specifications | nothing | none |
| `ToString()` <!-- M:System.Char.ToString --> | code and specifications | nothing | none |
| `ToUpperInvariant(char)` <!-- M:System.Char.ToUpperInvariant(System.Char) --> | code and specifications | nothing | none |
| `new Char()` <!-- M:System.Char.#ctor --> | code and specifications | nothing | none |

### DateOnly

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `AddDays(int)` <!-- M:System.DateOnly.AddDays(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddMonths(int)` <!-- M:System.DateOnly.AddMonths(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddYears(int)` <!-- M:System.DateOnly.AddYears(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `CompareTo(DateOnly)` <!-- M:System.DateOnly.CompareTo(System.DateOnly) --> | code and specifications | nothing | none |
| `CompareTo(object)` <!-- M:System.DateOnly.CompareTo(System.Object) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `Day` <!-- P:System.DateOnly.Day --> | code and specifications | nothing | none |
| `DayNumber` <!-- P:System.DateOnly.DayNumber --> | code and specifications | nothing | none |
| `DayOfWeek` <!-- P:System.DateOnly.DayOfWeek --> | code and specifications | nothing | none |
| `DayOfYear` <!-- P:System.DateOnly.DayOfYear --> | code and specifications | nothing | none |
| `Equals(DateOnly)` <!-- M:System.DateOnly.Equals(System.DateOnly) --> | code and specifications | nothing | none |
| `Equals(object)` <!-- M:System.DateOnly.Equals(System.Object) --> | code and specifications | nothing | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `FromDateTime(DateTime)` <!-- M:System.DateOnly.FromDateTime(System.DateTime) --> | code and specifications | nothing | none |
| `FromDayNumber(int)` <!-- M:System.DateOnly.FromDayNumber(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `GetHashCode()` <!-- M:System.DateOnly.GetHashCode --> | code only | nothing | none |
| `MaxValue` <!-- P:System.DateOnly.MaxValue --> | code and specifications | nothing | none |
| `MinValue` <!-- P:System.DateOnly.MinValue --> | code and specifications | nothing | none |
| `Month` <!-- P:System.DateOnly.Month --> | code and specifications | nothing | none |
| `ToDateTime(TimeOnly)` <!-- M:System.DateOnly.ToDateTime(System.TimeOnly) --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.DateOnly.ToString(System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `ToString(string, IFormatProvider)` <!-- M:System.DateOnly.ToString(System.String,System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TryParse(string, IFormatProvider, DateTimeStyles, out DateOnly)` <!-- M:System.DateOnly.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateOnly@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, IFormatProvider, out DateOnly)` <!-- M:System.DateOnly.TryParse(System.String,System.IFormatProvider,System.DateOnly@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParseExact(string, string, IFormatProvider, DateTimeStyles, out DateOnly)` <!-- M:System.DateOnly.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateOnly@) --> | code only | nothing | The format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard |
| `Year` <!-- P:System.DateOnly.Year --> | code and specifications | nothing | none |
| `new DateOnly()` <!-- M:System.DateOnly.#ctor --> | code and specifications | nothing | none |
| `new DateOnly(int, int, int)` <!-- M:System.DateOnly.#ctor(System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `operator !=(DateOnly, DateOnly)` <!-- M:System.DateOnly.op_Inequality(System.DateOnly,System.DateOnly) --> | code and specifications | nothing | none |
| `operator <(DateOnly, DateOnly)` <!-- M:System.DateOnly.op_LessThan(System.DateOnly,System.DateOnly) --> | code and specifications | nothing | none |
| `operator <=(DateOnly, DateOnly)` <!-- M:System.DateOnly.op_LessThanOrEqual(System.DateOnly,System.DateOnly) --> | code and specifications | nothing | none |
| `operator ==(DateOnly, DateOnly)` <!-- M:System.DateOnly.op_Equality(System.DateOnly,System.DateOnly) --> | code and specifications | nothing | none |
| `operator >(DateOnly, DateOnly)` <!-- M:System.DateOnly.op_GreaterThan(System.DateOnly,System.DateOnly) --> | code and specifications | nothing | none |
| `operator >=(DateOnly, DateOnly)` <!-- M:System.DateOnly.op_GreaterThanOrEqual(System.DateOnly,System.DateOnly) --> | code and specifications | nothing | none |

### DateTime

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(TimeSpan)` <!-- M:System.DateTime.Add(System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddDays(double)` <!-- M:System.DateTime.AddDays(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddHours(double)` <!-- M:System.DateTime.AddHours(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddMilliseconds(double)` <!-- M:System.DateTime.AddMilliseconds(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddMinutes(double)` <!-- M:System.DateTime.AddMinutes(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddMonths(int)` <!-- M:System.DateTime.AddMonths(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddSeconds(double)` <!-- M:System.DateTime.AddSeconds(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddTicks(long)` <!-- M:System.DateTime.AddTicks(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddYears(int)` <!-- M:System.DateTime.AddYears(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `CompareTo(DateTime)` <!-- M:System.DateTime.CompareTo(System.DateTime) --> | code and specifications | nothing | none |
| `CompareTo(object)` <!-- M:System.DateTime.CompareTo(System.Object) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `Date` <!-- P:System.DateTime.Date --> | code and specifications | nothing | none |
| `Day` <!-- P:System.DateTime.Day --> | code and specifications | nothing | none |
| `DayOfWeek` <!-- P:System.DateTime.DayOfWeek --> | code and specifications | nothing | none |
| `DayOfYear` <!-- P:System.DateTime.DayOfYear --> | code and specifications | nothing | none |
| `DaysInMonth(int, int)` <!-- M:System.DateTime.DaysInMonth(System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `Equals(DateTime)` <!-- M:System.DateTime.Equals(System.DateTime) --> | code and specifications | nothing | none |
| `Equals(object)` <!-- M:System.DateTime.Equals(System.Object) --> | code and specifications | nothing | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `GetHashCode()` <!-- M:System.DateTime.GetHashCode --> | code only | nothing | none |
| `Hour` <!-- P:System.DateTime.Hour --> | code and specifications | nothing | none |
| `IsLeapYear(int)` <!-- M:System.DateTime.IsLeapYear(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `MaxValue` <!-- F:System.DateTime.MaxValue --> | code and specifications | nothing | none |
| `Microsecond` <!-- P:System.DateTime.Microsecond --> | code and specifications | nothing | none |
| `Millisecond` <!-- P:System.DateTime.Millisecond --> | code and specifications | nothing | none |
| `MinValue` <!-- F:System.DateTime.MinValue --> | code and specifications | nothing | none |
| `Minute` <!-- P:System.DateTime.Minute --> | code and specifications | nothing | none |
| `Month` <!-- P:System.DateTime.Month --> | code and specifications | nothing | none |
| `Nanosecond` <!-- P:System.DateTime.Nanosecond --> | code and specifications | nothing | none |
| `Second` <!-- P:System.DateTime.Second --> | code and specifications | nothing | none |
| `Subtract(DateTime)` <!-- M:System.DateTime.Subtract(System.DateTime) --> | code and specifications | nothing | none |
| `Subtract(TimeSpan)` <!-- M:System.DateTime.Subtract(System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `Ticks` <!-- P:System.DateTime.Ticks --> | code and specifications | nothing | none |
| `TimeOfDay` <!-- P:System.DateTime.TimeOfDay --> | code and specifications | nothing | none |
| `ToString(string, IFormatProvider)` <!-- M:System.DateTime.ToString(System.String,System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TryParse(string, IFormatProvider, DateTimeStyles, out DateTime)` <!-- M:System.DateTime.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTime@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, the style DateTimeStyles.NoCurrentDateDefault \| DateTimeStyles.AdjustToUniversal \| DateTimeStyles.AssumeUniversal, and the out argument a local variable or discard |
| `TryParseExact(string, string, IFormatProvider, DateTimeStyles, out DateTime)` <!-- M:System.DateTime.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTime@) --> | code only | nothing | The format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard |
| `UnixEpoch` <!-- F:System.DateTime.UnixEpoch --> | code and specifications | nothing | none |
| `Year` <!-- P:System.DateTime.Year --> | code and specifications | nothing | none |
| `new DateTime()` <!-- M:System.DateTime.#ctor --> | code and specifications | nothing | none |
| `new DateTime(int, int, int)` <!-- M:System.DateTime.#ctor(System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new DateTime(int, int, int, int, int, int)` <!-- M:System.DateTime.#ctor(System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new DateTime(int, int, int, int, int, int, int)` <!-- M:System.DateTime.#ctor(System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new DateTime(long)` <!-- M:System.DateTime.#ctor(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator !=(DateTime, DateTime)` <!-- M:System.DateTime.op_Inequality(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |
| `operator +(DateTime, TimeSpan)` <!-- M:System.DateTime.op_Addition(System.DateTime,System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator -(DateTime, DateTime)` <!-- M:System.DateTime.op_Subtraction(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |
| `operator -(DateTime, TimeSpan)` <!-- M:System.DateTime.op_Subtraction(System.DateTime,System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator <(DateTime, DateTime)` <!-- M:System.DateTime.op_LessThan(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |
| `operator <=(DateTime, DateTime)` <!-- M:System.DateTime.op_LessThanOrEqual(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |
| `operator ==(DateTime, DateTime)` <!-- M:System.DateTime.op_Equality(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |
| `operator >(DateTime, DateTime)` <!-- M:System.DateTime.op_GreaterThan(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |
| `operator >=(DateTime, DateTime)` <!-- M:System.DateTime.op_GreaterThanOrEqual(System.DateTime,System.DateTime) --> | code and specifications | nothing | none |

### DateTimeOffset

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(TimeSpan)` <!-- M:System.DateTimeOffset.Add(System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddDays(double)` <!-- M:System.DateTimeOffset.AddDays(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddHours(double)` <!-- M:System.DateTimeOffset.AddHours(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddMilliseconds(double)` <!-- M:System.DateTimeOffset.AddMilliseconds(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddMinutes(double)` <!-- M:System.DateTimeOffset.AddMinutes(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddMonths(int)` <!-- M:System.DateTimeOffset.AddMonths(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddSeconds(double)` <!-- M:System.DateTimeOffset.AddSeconds(System.Double) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | The offset must be an integral value or an exact finite constant |
| `AddTicks(long)` <!-- M:System.DateTimeOffset.AddTicks(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `AddYears(int)` <!-- M:System.DateTimeOffset.AddYears(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `CompareTo(DateTimeOffset)` <!-- M:System.DateTimeOffset.CompareTo(System.DateTimeOffset) --> | code and specifications | nothing | none |
| `DateTime` <!-- P:System.DateTimeOffset.DateTime --> | code and specifications | nothing | none |
| `Day` <!-- P:System.DateTimeOffset.Day --> | code and specifications | nothing | none |
| `DayOfWeek` <!-- P:System.DateTimeOffset.DayOfWeek --> | code and specifications | nothing | none |
| `DayOfYear` <!-- P:System.DateTimeOffset.DayOfYear --> | code and specifications | nothing | none |
| `Equals(DateTimeOffset)` <!-- M:System.DateTimeOffset.Equals(System.DateTimeOffset) --> | code and specifications | nothing | none |
| `Equals(object)` <!-- M:System.DateTimeOffset.Equals(System.Object) --> | code and specifications | nothing | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `FromUnixTimeMilliseconds(long)` <!-- M:System.DateTimeOffset.FromUnixTimeMilliseconds(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromUnixTimeSeconds(long)` <!-- M:System.DateTimeOffset.FromUnixTimeSeconds(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `GetHashCode()` <!-- M:System.DateTimeOffset.GetHashCode --> | code only | nothing | none |
| `Hour` <!-- P:System.DateTimeOffset.Hour --> | code and specifications | nothing | none |
| `MaxValue` <!-- F:System.DateTimeOffset.MaxValue --> | code and specifications | nothing | none |
| `Microsecond` <!-- P:System.DateTimeOffset.Microsecond --> | code and specifications | nothing | none |
| `Millisecond` <!-- P:System.DateTimeOffset.Millisecond --> | code and specifications | nothing | none |
| `MinValue` <!-- F:System.DateTimeOffset.MinValue --> | code and specifications | nothing | none |
| `Minute` <!-- P:System.DateTimeOffset.Minute --> | code and specifications | nothing | none |
| `Month` <!-- P:System.DateTimeOffset.Month --> | code and specifications | nothing | none |
| `Nanosecond` <!-- P:System.DateTimeOffset.Nanosecond --> | code and specifications | nothing | none |
| `Offset` <!-- P:System.DateTimeOffset.Offset --> | code and specifications | nothing | none |
| `Second` <!-- P:System.DateTimeOffset.Second --> | code and specifications | nothing | none |
| `Subtract(DateTimeOffset)` <!-- M:System.DateTimeOffset.Subtract(System.DateTimeOffset) --> | code and specifications | nothing | none |
| `Subtract(TimeSpan)` <!-- M:System.DateTimeOffset.Subtract(System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `Ticks` <!-- P:System.DateTimeOffset.Ticks --> | code and specifications | nothing | none |
| `ToOffset(TimeSpan)` <!-- M:System.DateTimeOffset.ToOffset(System.TimeSpan) --> | code and specifications | `ArgumentException`: the offset must be a whole number of minutes<br>`ArgumentOutOfRangeException`: the call's requirements must hold<br>`ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `ToString(string, IFormatProvider)` <!-- M:System.DateTimeOffset.ToString(System.String,System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `ToUnixTimeMilliseconds()` <!-- M:System.DateTimeOffset.ToUnixTimeMilliseconds --> | code and specifications | nothing | none |
| `ToUnixTimeSeconds()` <!-- M:System.DateTimeOffset.ToUnixTimeSeconds --> | code and specifications | nothing | none |
| `TryParseExact(string, string, IFormatProvider, DateTimeStyles, out DateTimeOffset)` <!-- M:System.DateTimeOffset.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTimeOffset@) --> | code only | nothing | The format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard |
| `UnixEpoch` <!-- F:System.DateTimeOffset.UnixEpoch --> | code and specifications | nothing | none |
| `UtcDateTime` <!-- P:System.DateTimeOffset.UtcDateTime --> | code and specifications | nothing | none |
| `UtcTicks` <!-- P:System.DateTimeOffset.UtcTicks --> | code and specifications | nothing | none |
| `Year` <!-- P:System.DateTimeOffset.Year --> | code and specifications | nothing | none |
| `new DateTimeOffset()` <!-- M:System.DateTimeOffset.#ctor --> | code and specifications | nothing | none |
| `new DateTimeOffset(int, int, int, int, int, int, TimeSpan)` <!-- M:System.DateTimeOffset.#ctor(System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold<br>`ArgumentException`: the offset must be a whole number of minutes<br>`ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `new DateTimeOffset(long, TimeSpan)` <!-- M:System.DateTimeOffset.#ctor(System.Int64,System.TimeSpan) --> | code and specifications | `ArgumentException`: the offset must be a whole number of minutes<br>`ArgumentOutOfRangeException`: the call's requirements must hold<br>`ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator !=(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_Inequality(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |
| `operator +(DateTimeOffset, TimeSpan)` <!-- M:System.DateTimeOffset.op_Addition(System.DateTimeOffset,System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator -(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_Subtraction(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |
| `operator -(DateTimeOffset, TimeSpan)` <!-- M:System.DateTimeOffset.op_Subtraction(System.DateTimeOffset,System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator <(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_LessThan(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |
| `operator <=(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_LessThanOrEqual(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |
| `operator ==(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_Equality(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |
| `operator >(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_GreaterThan(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |
| `operator >=(DateTimeOffset, DateTimeOffset)` <!-- M:System.DateTimeOffset.op_GreaterThanOrEqual(System.DateTimeOffset,System.DateTimeOffset) --> | code and specifications | nothing | none |

### Decimal

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(decimal)` <!-- M:System.Decimal.Abs(System.Decimal) --> | code and specifications | nothing | none |
| `Add(decimal, decimal)` <!-- M:System.Decimal.Add(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Ceiling(decimal)` <!-- M:System.Decimal.Ceiling(System.Decimal) --> | code and specifications | nothing | none |
| `Clamp(decimal, decimal, decimal)` <!-- M:System.Decimal.Clamp(System.Decimal,System.Decimal,System.Decimal) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Divide(decimal, decimal)` <!-- M:System.Decimal.Divide(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`DivideByZeroException`: the divisor must not be zero | none |
| `Equals(decimal)` <!-- M:System.Decimal.Equals(System.Decimal) --> | code and specifications | nothing | none |
| `Floor(decimal)` <!-- M:System.Decimal.Floor(System.Decimal) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Decimal.GetHashCode --> | code only | nothing | none |
| `Max(decimal, decimal)` <!-- M:System.Decimal.Max(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `Min(decimal, decimal)` <!-- M:System.Decimal.Min(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `Multiply(decimal, decimal)` <!-- M:System.Decimal.Multiply(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Remainder(decimal, decimal)` <!-- M:System.Decimal.Remainder(System.Decimal,System.Decimal) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `Round(decimal)` <!-- M:System.Decimal.Round(System.Decimal) --> | code and specifications | nothing | none |
| `Round(decimal, MidpointRounding)` <!-- M:System.Decimal.Round(System.Decimal,System.MidpointRounding) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..28) and the MidpointRounding mode must be constants |
| `Round(decimal, int)` <!-- M:System.Decimal.Round(System.Decimal,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits argument must be a constant in 0..28 |
| `Round(decimal, int, MidpointRounding)` <!-- M:System.Decimal.Round(System.Decimal,System.Int32,System.MidpointRounding) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..28) and the MidpointRounding mode must be constants |
| `Sign(decimal)` <!-- M:System.Decimal.Sign(System.Decimal) --> | code and specifications | nothing | none |
| `Subtract(decimal, decimal)` <!-- M:System.Decimal.Subtract(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `ToString(IFormatProvider)` <!-- M:System.Decimal.ToString(System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `ToString(string, IFormatProvider)` <!-- M:System.Decimal.ToString(System.String,System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `Truncate(decimal)` <!-- M:System.Decimal.Truncate(System.Decimal) --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, out decimal)` <!-- M:System.Decimal.TryParse(System.String,System.IFormatProvider,System.Decimal@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out decimal)` <!-- M:System.Decimal.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Decimal@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `explicit operator byte(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Byte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator char(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Char --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator decimal(double)` <!-- M:System.Decimal.op_Explicit(System.Double)~System.Decimal --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator decimal(float)` <!-- M:System.Decimal.op_Explicit(System.Single)~System.Decimal --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator double(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Double --> | code and specifications | nothing | none |
| `explicit operator float(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Single --> | code and specifications | nothing | none |
| `explicit operator int(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Int32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator long(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Int64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator sbyte(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.SByte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator short(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.Int16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator uint(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.UInt32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator ulong(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.UInt64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator ushort(decimal)` <!-- M:System.Decimal.op_Explicit(System.Decimal)~System.UInt16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `implicit operator decimal(byte)` <!-- M:System.Decimal.op_Implicit(System.Byte)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(char)` <!-- M:System.Decimal.op_Implicit(System.Char)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(int)` <!-- M:System.Decimal.op_Implicit(System.Int32)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(long)` <!-- M:System.Decimal.op_Implicit(System.Int64)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(sbyte)` <!-- M:System.Decimal.op_Implicit(System.SByte)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(short)` <!-- M:System.Decimal.op_Implicit(System.Int16)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(uint)` <!-- M:System.Decimal.op_Implicit(System.UInt32)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(ulong)` <!-- M:System.Decimal.op_Implicit(System.UInt64)~System.Decimal --> | code and specifications | nothing | none |
| `implicit operator decimal(ushort)` <!-- M:System.Decimal.op_Implicit(System.UInt16)~System.Decimal --> | code and specifications | nothing | none |
| `new Decimal()` <!-- M:System.Decimal.#ctor --> | code and specifications | nothing | none |
| `operator !=(decimal, decimal)` <!-- M:System.Decimal.op_Inequality(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `operator %(decimal, decimal)` <!-- M:System.Decimal.op_Modulus(System.Decimal,System.Decimal) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `operator *(decimal, decimal)` <!-- M:System.Decimal.op_Multiply(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator +(decimal)` <!-- M:System.Decimal.op_UnaryPlus(System.Decimal) --> | code and specifications | nothing | none |
| `operator +(decimal, decimal)` <!-- M:System.Decimal.op_Addition(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator ++(decimal)` <!-- M:System.Decimal.op_Increment(System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator -(decimal)` <!-- M:System.Decimal.op_UnaryNegation(System.Decimal) --> | code and specifications | nothing | none |
| `operator -(decimal, decimal)` <!-- M:System.Decimal.op_Subtraction(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator --(decimal)` <!-- M:System.Decimal.op_Decrement(System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator /(decimal, decimal)` <!-- M:System.Decimal.op_Division(System.Decimal,System.Decimal) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`DivideByZeroException`: the divisor must not be zero | none |
| `operator <(decimal, decimal)` <!-- M:System.Decimal.op_LessThan(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `operator <=(decimal, decimal)` <!-- M:System.Decimal.op_LessThanOrEqual(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `operator ==(decimal, decimal)` <!-- M:System.Decimal.op_Equality(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `operator >(decimal, decimal)` <!-- M:System.Decimal.op_GreaterThan(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `operator >=(decimal, decimal)` <!-- M:System.Decimal.op_GreaterThanOrEqual(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |

### Double

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(double)` <!-- M:System.Double.Abs(System.Double) --> | code and specifications | nothing | none |
| `Acos(double)` <!-- M:System.Double.Acos(System.Double) --> | code and specifications | nothing | none |
| `Asin(double)` <!-- M:System.Double.Asin(System.Double) --> | code and specifications | nothing | none |
| `Atan(double)` <!-- M:System.Double.Atan(System.Double) --> | code and specifications | nothing | none |
| `Atan2(double, double)` <!-- M:System.Double.Atan2(System.Double,System.Double) --> | code and specifications | nothing | none |
| `BitDecrement(double)` <!-- M:System.Double.BitDecrement(System.Double) --> | code and specifications | nothing | none |
| `BitIncrement(double)` <!-- M:System.Double.BitIncrement(System.Double) --> | code and specifications | nothing | none |
| `Cbrt(double)` <!-- M:System.Double.Cbrt(System.Double) --> | code and specifications | nothing | none |
| `Ceiling(double)` <!-- M:System.Double.Ceiling(System.Double) --> | code and specifications | nothing | none |
| `Clamp(double, double, double)` <!-- M:System.Double.Clamp(System.Double,System.Double,System.Double) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `CompareTo(double)` <!-- M:System.Double.CompareTo(System.Double) --> | code and specifications | nothing | none |
| `CopySign(double, double)` <!-- M:System.Double.CopySign(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Cos(double)` <!-- M:System.Double.Cos(System.Double) --> | code and specifications | nothing | none |
| `Cosh(double)` <!-- M:System.Double.Cosh(System.Double) --> | code and specifications | nothing | none |
| `Equals(double)` <!-- M:System.Double.Equals(System.Double) --> | code and specifications | nothing | none |
| `Exp(double)` <!-- M:System.Double.Exp(System.Double) --> | code and specifications | nothing | none |
| `Floor(double)` <!-- M:System.Double.Floor(System.Double) --> | code and specifications | nothing | none |
| `FusedMultiplyAdd(double, double, double)` <!-- M:System.Double.FusedMultiplyAdd(System.Double,System.Double,System.Double) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Double.GetHashCode --> | code only | nothing | none |
| `Hypot(double, double)` <!-- M:System.Double.Hypot(System.Double,System.Double) --> | code and specifications | nothing | none |
| `ILogB(double)` <!-- M:System.Double.ILogB(System.Double) --> | code and specifications | nothing | none |
| `IsFinite(double)` <!-- M:System.Double.IsFinite(System.Double) --> | code and specifications | nothing | none |
| `IsInfinity(double)` <!-- M:System.Double.IsInfinity(System.Double) --> | code and specifications | nothing | none |
| `IsNaN(double)` <!-- M:System.Double.IsNaN(System.Double) --> | code and specifications | nothing | none |
| `IsNegative(double)` <!-- M:System.Double.IsNegative(System.Double) --> | code and specifications | nothing | none |
| `IsNegativeInfinity(double)` <!-- M:System.Double.IsNegativeInfinity(System.Double) --> | code and specifications | nothing | none |
| `IsNormal(double)` <!-- M:System.Double.IsNormal(System.Double) --> | code and specifications | nothing | none |
| `IsPositiveInfinity(double)` <!-- M:System.Double.IsPositiveInfinity(System.Double) --> | code and specifications | nothing | none |
| `IsSubnormal(double)` <!-- M:System.Double.IsSubnormal(System.Double) --> | code and specifications | nothing | none |
| `Log(double)` <!-- M:System.Double.Log(System.Double) --> | code and specifications | nothing | none |
| `Log10(double)` <!-- M:System.Double.Log10(System.Double) --> | code and specifications | nothing | none |
| `Log2(double)` <!-- M:System.Double.Log2(System.Double) --> | code and specifications | nothing | none |
| `Max(double, double)` <!-- M:System.Double.Max(System.Double,System.Double) --> | code and specifications | nothing | none |
| `MaxNumber(double, double)` <!-- M:System.Double.MaxNumber(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Min(double, double)` <!-- M:System.Double.Min(System.Double,System.Double) --> | code and specifications | nothing | none |
| `MinNumber(double, double)` <!-- M:System.Double.MinNumber(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Pow(double, double)` <!-- M:System.Double.Pow(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Round(double)` <!-- M:System.Double.Round(System.Double) --> | code and specifications | nothing | none |
| `Round(double, MidpointRounding)` <!-- M:System.Double.Round(System.Double,System.MidpointRounding) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The MidpointRounding mode must be a constant |
| `Round(double, int)` <!-- M:System.Double.Round(System.Double,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits argument must be a constant in 0..15 |
| `Round(double, int, MidpointRounding)` <!-- M:System.Double.Round(System.Double,System.Int32,System.MidpointRounding) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..15) and the MidpointRounding mode must be constants |
| `ScaleB(double, int)` <!-- M:System.Double.ScaleB(System.Double,System.Int32) --> | code and specifications | nothing | none |
| `Sign(double)` <!-- M:System.Double.Sign(System.Double) --> | code and specifications | `ArithmeticException`: the number must not be NaN | none |
| `Sin(double)` <!-- M:System.Double.Sin(System.Double) --> | code and specifications | nothing | none |
| `Sinh(double)` <!-- M:System.Double.Sinh(System.Double) --> | code and specifications | nothing | none |
| `Sqrt(double)` <!-- M:System.Double.Sqrt(System.Double) --> | code and specifications | nothing | none |
| `Tan(double)` <!-- M:System.Double.Tan(System.Double) --> | code and specifications | nothing | none |
| `Tanh(double)` <!-- M:System.Double.Tanh(System.Double) --> | code and specifications | nothing | none |
| `Truncate(double)` <!-- M:System.Double.Truncate(System.Double) --> | code and specifications | nothing | none |
| `new Double()` <!-- M:System.Double.#ctor --> | code and specifications | nothing | none |
| `operator !=(double, double)` <!-- M:System.Double.op_Inequality(System.Double,System.Double) --> | code and specifications | nothing | none |
| `operator <(double, double)` <!-- M:System.Double.op_LessThan(System.Double,System.Double) --> | code and specifications | nothing | none |
| `operator <=(double, double)` <!-- M:System.Double.op_LessThanOrEqual(System.Double,System.Double) --> | code and specifications | nothing | none |
| `operator ==(double, double)` <!-- M:System.Double.op_Equality(System.Double,System.Double) --> | code and specifications | nothing | none |
| `operator >(double, double)` <!-- M:System.Double.op_GreaterThan(System.Double,System.Double) --> | code and specifications | nothing | none |
| `operator >=(double, double)` <!-- M:System.Double.op_GreaterThanOrEqual(System.Double,System.Double) --> | code and specifications | nothing | none |

### Guid

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Empty` <!-- F:System.Guid.Empty --> | code and specifications | nothing | none |
| `Equals(Guid)` <!-- M:System.Guid.Equals(System.Guid) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Guid.GetHashCode --> | code only | nothing | none |
| `ToString()` <!-- M:System.Guid.ToString --> | code only | nothing | none |
| `ToString(string)` <!-- M:System.Guid.ToString(System.String) --> | code only | nothing | The format specifier must be a constant "D", "N", "B" or "P" |
| `TryParse(string, IFormatProvider, out Guid)` <!-- M:System.Guid.TryParse(System.String,System.IFormatProvider,System.Guid@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, out Guid)` <!-- M:System.Guid.TryParse(System.String,System.Guid@) --> | code only | nothing | The out argument must be a local variable or discard |
| `TryParseExact(string, string, out Guid)` <!-- M:System.Guid.TryParseExact(System.String,System.String,System.Guid@) --> | code only | nothing | The format must be a constant "D", "N", "B", "P" or "X", and the out argument a local variable or discard |
| `new Guid()` <!-- M:System.Guid.#ctor --> | code and specifications | nothing | none |
| `operator !=(Guid, Guid)` <!-- M:System.Guid.op_Inequality(System.Guid,System.Guid) --> | code and specifications | nothing | none |
| `operator <(Guid, Guid)` <!-- M:System.Guid.op_LessThan(System.Guid,System.Guid) --> | code and specifications | nothing | none |
| `operator <=(Guid, Guid)` <!-- M:System.Guid.op_LessThanOrEqual(System.Guid,System.Guid) --> | code and specifications | nothing | none |
| `operator ==(Guid, Guid)` <!-- M:System.Guid.op_Equality(System.Guid,System.Guid) --> | code and specifications | nothing | none |
| `operator >(Guid, Guid)` <!-- M:System.Guid.op_GreaterThan(System.Guid,System.Guid) --> | code and specifications | nothing | none |
| `operator >=(Guid, Guid)` <!-- M:System.Guid.op_GreaterThanOrEqual(System.Guid,System.Guid) --> | code and specifications | nothing | none |

### Half

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `CompareTo(Half)` <!-- M:System.Half.CompareTo(System.Half) --> | code and specifications | nothing | none |
| `Equals(Half)` <!-- M:System.Half.Equals(System.Half) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Half.GetHashCode --> | code only | nothing | none |
| `checked explicit operator Int128(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.Int128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator byte(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.Byte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator char(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.Char --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator int(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.Int32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator long(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.Int64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator nint(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.IntPtr --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator nuint(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.UIntPtr --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator sbyte(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.SByte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator short(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.Int16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator uint(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.UInt32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator ulong(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.UInt64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator ushort(Half)` <!-- M:System.Half.op_CheckedExplicit(System.Half)~System.UInt16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator Half(char)` <!-- M:System.Half.op_Explicit(System.Char)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(decimal)` <!-- M:System.Half.op_Explicit(System.Decimal)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(double)` <!-- M:System.Half.op_Explicit(System.Double)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(float)` <!-- M:System.Half.op_Explicit(System.Single)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(int)` <!-- M:System.Half.op_Explicit(System.Int32)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(long)` <!-- M:System.Half.op_Explicit(System.Int64)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(nint)` <!-- M:System.Half.op_Explicit(System.IntPtr)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(nuint)` <!-- M:System.Half.op_Explicit(System.UIntPtr)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(short)` <!-- M:System.Half.op_Explicit(System.Int16)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(uint)` <!-- M:System.Half.op_Explicit(System.UInt32)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(ulong)` <!-- M:System.Half.op_Explicit(System.UInt64)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Half(ushort)` <!-- M:System.Half.op_Explicit(System.UInt16)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Int128(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Int128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator byte(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Byte --> | code and specifications | nothing | none |
| `explicit operator char(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Char --> | code and specifications | nothing | none |
| `explicit operator decimal(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Decimal --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator double(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Double --> | code and specifications | nothing | none |
| `explicit operator float(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Single --> | code and specifications | nothing | none |
| `explicit operator int(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Int32 --> | code and specifications | nothing | none |
| `explicit operator long(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Int64 --> | code and specifications | nothing | none |
| `explicit operator nint(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.IntPtr --> | code and specifications | nothing | none |
| `explicit operator nuint(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.UIntPtr --> | code and specifications | nothing | none |
| `explicit operator sbyte(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.SByte --> | code and specifications | nothing | none |
| `explicit operator short(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.Int16 --> | code and specifications | nothing | none |
| `explicit operator uint(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.UInt32 --> | code and specifications | nothing | none |
| `explicit operator ulong(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.UInt64 --> | code and specifications | nothing | none |
| `explicit operator ushort(Half)` <!-- M:System.Half.op_Explicit(System.Half)~System.UInt16 --> | code and specifications | nothing | none |
| `implicit operator Half(byte)` <!-- M:System.Half.op_Implicit(System.Byte)~System.Half --> | code and specifications | nothing | none |
| `implicit operator Half(sbyte)` <!-- M:System.Half.op_Implicit(System.SByte)~System.Half --> | code and specifications | nothing | none |
| `operator !=(Half, Half)` <!-- M:System.Half.op_Inequality(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator %(Half, Half)` <!-- M:System.Half.op_Modulus(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator *(Half, Half)` <!-- M:System.Half.op_Multiply(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator +(Half)` <!-- M:System.Half.op_UnaryPlus(System.Half) --> | code and specifications | nothing | none |
| `operator +(Half, Half)` <!-- M:System.Half.op_Addition(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator ++(Half)` <!-- M:System.Half.op_Increment(System.Half) --> | code and specifications | nothing | none |
| `operator -(Half)` <!-- M:System.Half.op_UnaryNegation(System.Half) --> | code and specifications | nothing | none |
| `operator -(Half, Half)` <!-- M:System.Half.op_Subtraction(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator --(Half)` <!-- M:System.Half.op_Decrement(System.Half) --> | code and specifications | nothing | none |
| `operator /(Half, Half)` <!-- M:System.Half.op_Division(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator <(Half, Half)` <!-- M:System.Half.op_LessThan(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator <=(Half, Half)` <!-- M:System.Half.op_LessThanOrEqual(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator ==(Half, Half)` <!-- M:System.Half.op_Equality(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator >(Half, Half)` <!-- M:System.Half.op_GreaterThan(System.Half,System.Half) --> | code and specifications | nothing | none |
| `operator >=(Half, Half)` <!-- M:System.Half.op_GreaterThanOrEqual(System.Half,System.Half) --> | code and specifications | nothing | none |

### IEquatable<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(T)` <!-- M:System.IEquatable`1.Equals(`0) --> | code and specifications | nothing | The receiver must be a value of a type parameter (through an interface it runs the Equals of any type that implements it, which is not known to be checked) |

### Index

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `End` <!-- P:System.Index.End --> | code and specifications | nothing | none |
| `Equals(Index)` <!-- M:System.Index.Equals(System.Index) --> | code and specifications | nothing | none |
| `FromEnd(int)` <!-- M:System.Index.FromEnd(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `FromStart(int)` <!-- M:System.Index.FromStart(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `GetOffset(int)` <!-- M:System.Index.GetOffset(System.Int32) --> | code and specifications | nothing | none |
| `IsFromEnd` <!-- P:System.Index.IsFromEnd --> | code and specifications | nothing | none |
| `Start` <!-- P:System.Index.Start --> | code and specifications | nothing | none |
| `Value` <!-- P:System.Index.Value --> | code and specifications | nothing | none |
| `implicit operator Index(int)` <!-- M:System.Index.op_Implicit(System.Int32)~System.Index --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |

### Int128

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(Int128)` <!-- M:System.Int128.Equals(System.Int128) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Int128.GetHashCode --> | code only | nothing | none |
| `MaxValue` <!-- P:System.Int128.MaxValue --> | code and specifications | nothing | none |
| `MinValue` <!-- P:System.Int128.MinValue --> | code and specifications | nothing | none |
| `NegativeOne` <!-- P:System.Int128.NegativeOne --> | code and specifications | nothing | none |
| `One` <!-- P:System.Int128.One --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.Int128.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `Zero` <!-- P:System.Int128.Zero --> | code and specifications | nothing | none |
| `checked explicit operator Int128(double)` <!-- M:System.Int128.op_CheckedExplicit(System.Double)~System.Int128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator Int128(float)` <!-- M:System.Int128.op_CheckedExplicit(System.Single)~System.Int128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator byte(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.Byte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator char(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.Char --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator int(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.Int32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator long(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.Int64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator nint(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.IntPtr --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator nuint(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.UIntPtr --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator sbyte(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.SByte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator short(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.Int16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator uint(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator ulong(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator ushort(Int128)` <!-- M:System.Int128.op_CheckedExplicit(System.Int128)~System.UInt16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator Half(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Int128(decimal)` <!-- M:System.Int128.op_Explicit(System.Decimal)~System.Int128 --> | code and specifications | nothing | none |
| `explicit operator Int128(double)` <!-- M:System.Int128.op_Explicit(System.Double)~System.Int128 --> | code and specifications | nothing | none |
| `explicit operator Int128(float)` <!-- M:System.Int128.op_Explicit(System.Single)~System.Int128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator byte(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Byte --> | code and specifications | nothing | none |
| `explicit operator char(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Char --> | code and specifications | nothing | none |
| `explicit operator decimal(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Decimal --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator double(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Double --> | code and specifications | nothing | none |
| `explicit operator float(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Single --> | code and specifications | nothing | none |
| `explicit operator int(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Int32 --> | code and specifications | nothing | none |
| `explicit operator long(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Int64 --> | code and specifications | nothing | none |
| `explicit operator nint(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.IntPtr --> | code and specifications | nothing | none |
| `explicit operator nuint(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.UIntPtr --> | code and specifications | nothing | none |
| `explicit operator sbyte(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.SByte --> | code and specifications | nothing | none |
| `explicit operator short(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.Int16 --> | code and specifications | nothing | none |
| `explicit operator uint(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.UInt32 --> | code and specifications | nothing | none |
| `explicit operator ulong(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.UInt64 --> | code and specifications | nothing | none |
| `explicit operator ushort(Int128)` <!-- M:System.Int128.op_Explicit(System.Int128)~System.UInt16 --> | code and specifications | nothing | none |
| `implicit operator Int128(byte)` <!-- M:System.Int128.op_Implicit(System.Byte)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(char)` <!-- M:System.Int128.op_Implicit(System.Char)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(int)` <!-- M:System.Int128.op_Implicit(System.Int32)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(long)` <!-- M:System.Int128.op_Implicit(System.Int64)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(nint)` <!-- M:System.Int128.op_Implicit(System.IntPtr)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(nuint)` <!-- M:System.Int128.op_Implicit(System.UIntPtr)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(sbyte)` <!-- M:System.Int128.op_Implicit(System.SByte)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(short)` <!-- M:System.Int128.op_Implicit(System.Int16)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(uint)` <!-- M:System.Int128.op_Implicit(System.UInt32)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(ulong)` <!-- M:System.Int128.op_Implicit(System.UInt64)~System.Int128 --> | code and specifications | nothing | none |
| `implicit operator Int128(ushort)` <!-- M:System.Int128.op_Implicit(System.UInt16)~System.Int128 --> | code and specifications | nothing | none |
| `op_CheckedDecrement(Int128)` <!-- M:System.Int128.op_CheckedDecrement(System.Int128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `op_CheckedIncrement(Int128)` <!-- M:System.Int128.op_CheckedIncrement(System.Int128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator !=(Int128, Int128)` <!-- M:System.Int128.op_Inequality(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator %(Int128, Int128)` <!-- M:System.Int128.op_Modulus(System.Int128,System.Int128) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`SystemException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `operator &(Int128, Int128)` <!-- M:System.Int128.op_BitwiseAnd(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator *(Int128, Int128)` <!-- M:System.Int128.op_Multiply(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator +(Int128)` <!-- M:System.Int128.op_UnaryPlus(System.Int128) --> | code and specifications | nothing | none |
| `operator +(Int128, Int128)` <!-- M:System.Int128.op_Addition(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator ++(Int128)` <!-- M:System.Int128.op_Increment(System.Int128) --> | code and specifications | nothing | none |
| `operator -(Int128)` <!-- M:System.Int128.op_UnaryNegation(System.Int128) --> | code and specifications | nothing | none |
| `operator -(Int128, Int128)` <!-- M:System.Int128.op_Subtraction(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator --(Int128)` <!-- M:System.Int128.op_Decrement(System.Int128) --> | code and specifications | nothing | none |
| `operator /(Int128, Int128)` <!-- M:System.Int128.op_Division(System.Int128,System.Int128) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`SystemException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `operator <(Int128, Int128)` <!-- M:System.Int128.op_LessThan(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator <=(Int128, Int128)` <!-- M:System.Int128.op_LessThanOrEqual(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator ==(Int128, Int128)` <!-- M:System.Int128.op_Equality(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator >(Int128, Int128)` <!-- M:System.Int128.op_GreaterThan(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator >=(Int128, Int128)` <!-- M:System.Int128.op_GreaterThanOrEqual(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator \|(Int128, Int128)` <!-- M:System.Int128.op_BitwiseOr(System.Int128,System.Int128) --> | code and specifications | nothing | none |
| `operator checked *(Int128, Int128)` <!-- M:System.Int128.op_CheckedMultiply(System.Int128,System.Int128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked +(Int128, Int128)` <!-- M:System.Int128.op_CheckedAddition(System.Int128,System.Int128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked -(Int128)` <!-- M:System.Int128.op_CheckedUnaryNegation(System.Int128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked -(Int128, Int128)` <!-- M:System.Int128.op_CheckedSubtraction(System.Int128,System.Int128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked /(Int128, Int128)` <!-- M:System.Int128.op_CheckedDivision(System.Int128,System.Int128) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`SystemException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |

### Int16

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(short)` <!-- M:System.Int16.Equals(System.Int16) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Int16.GetHashCode --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.Int16.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TryParse(string, IFormatProvider, out short)` <!-- M:System.Int16.TryParse(System.String,System.IFormatProvider,System.Int16@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out short)` <!-- M:System.Int16.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int16@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new Int16()` <!-- M:System.Int16.#ctor --> | code and specifications | nothing | none |

### Int32

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(int)` <!-- M:System.Int32.Abs(System.Int32) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `BigMul(int, int)` <!-- M:System.Int32.BigMul(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `Clamp(int, int, int)` <!-- M:System.Int32.Clamp(System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `CopySign(int, int)` <!-- M:System.Int32.CopySign(System.Int32,System.Int32) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `DivRem(int, int)` <!-- M:System.Int32.DivRem(System.Int32,System.Int32) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `Equals(int)` <!-- M:System.Int32.Equals(System.Int32) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Int32.GetHashCode --> | code only | nothing | none |
| `IsEvenInteger(int)` <!-- M:System.Int32.IsEvenInteger(System.Int32) --> | code and specifications | nothing | none |
| `IsOddInteger(int)` <!-- M:System.Int32.IsOddInteger(System.Int32) --> | code and specifications | nothing | none |
| `IsPow2(int)` <!-- M:System.Int32.IsPow2(System.Int32) --> | code and specifications | nothing | none |
| `LeadingZeroCount(int)` <!-- M:System.Int32.LeadingZeroCount(System.Int32) --> | code and specifications | nothing | none |
| `Log2(int)` <!-- M:System.Int32.Log2(System.Int32) --> | code and specifications | `SystemException`: the call's requirements must hold | none |
| `Max(int, int)` <!-- M:System.Int32.Max(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `Min(int, int)` <!-- M:System.Int32.Min(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `PopCount(int)` <!-- M:System.Int32.PopCount(System.Int32) --> | code and specifications | nothing | none |
| `RotateLeft(int, int)` <!-- M:System.Int32.RotateLeft(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(int, int)` <!-- M:System.Int32.RotateRight(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `Sign(int)` <!-- M:System.Int32.Sign(System.Int32) --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.Int32.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrailingZeroCount(int)` <!-- M:System.Int32.TrailingZeroCount(System.Int32) --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, out int)` <!-- M:System.Int32.TryParse(System.String,System.IFormatProvider,System.Int32@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out int)` <!-- M:System.Int32.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int32@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new Int32()` <!-- M:System.Int32.#ctor --> | code and specifications | nothing | none |

### Int64

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(long)` <!-- M:System.Int64.Abs(System.Int64) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `BigMul(long, long)` <!-- M:System.Int64.BigMul(System.Int64,System.Int64) --> | code and specifications | nothing | none |
| `Clamp(long, long, long)` <!-- M:System.Int64.Clamp(System.Int64,System.Int64,System.Int64) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `CopySign(long, long)` <!-- M:System.Int64.CopySign(System.Int64,System.Int64) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `DivRem(long, long)` <!-- M:System.Int64.DivRem(System.Int64,System.Int64) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `Equals(long)` <!-- M:System.Int64.Equals(System.Int64) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Int64.GetHashCode --> | code only | nothing | none |
| `IsEvenInteger(long)` <!-- M:System.Int64.IsEvenInteger(System.Int64) --> | code and specifications | nothing | none |
| `IsOddInteger(long)` <!-- M:System.Int64.IsOddInteger(System.Int64) --> | code and specifications | nothing | none |
| `IsPow2(long)` <!-- M:System.Int64.IsPow2(System.Int64) --> | code and specifications | nothing | none |
| `LeadingZeroCount(long)` <!-- M:System.Int64.LeadingZeroCount(System.Int64) --> | code and specifications | nothing | none |
| `Log2(long)` <!-- M:System.Int64.Log2(System.Int64) --> | code and specifications | `SystemException`: the call's requirements must hold | none |
| `Max(long, long)` <!-- M:System.Int64.Max(System.Int64,System.Int64) --> | code and specifications | nothing | none |
| `Min(long, long)` <!-- M:System.Int64.Min(System.Int64,System.Int64) --> | code and specifications | nothing | none |
| `PopCount(long)` <!-- M:System.Int64.PopCount(System.Int64) --> | code and specifications | nothing | none |
| `RotateLeft(long, int)` <!-- M:System.Int64.RotateLeft(System.Int64,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(long, int)` <!-- M:System.Int64.RotateRight(System.Int64,System.Int32) --> | code and specifications | nothing | none |
| `Sign(long)` <!-- M:System.Int64.Sign(System.Int64) --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.Int64.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrailingZeroCount(long)` <!-- M:System.Int64.TrailingZeroCount(System.Int64) --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, out long)` <!-- M:System.Int64.TryParse(System.String,System.IFormatProvider,System.Int64@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out long)` <!-- M:System.Int64.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int64@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new Int64()` <!-- M:System.Int64.#ctor --> | code and specifications | nothing | none |

### IntPtr

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `CopySign(nint, nint)` <!-- M:System.IntPtr.CopySign(System.IntPtr,System.IntPtr) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `DivRem(nint, nint)` <!-- M:System.IntPtr.DivRem(System.IntPtr,System.IntPtr) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `Equals(nint)` <!-- M:System.IntPtr.Equals(System.IntPtr) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.IntPtr.GetHashCode --> | code only | nothing | none |
| `IsEvenInteger(nint)` <!-- M:System.IntPtr.IsEvenInteger(System.IntPtr) --> | code and specifications | nothing | none |
| `IsOddInteger(nint)` <!-- M:System.IntPtr.IsOddInteger(System.IntPtr) --> | code and specifications | nothing | none |
| `IsPow2(nint)` <!-- M:System.IntPtr.IsPow2(System.IntPtr) --> | code and specifications | nothing | none |
| `LeadingZeroCount(nint)` <!-- M:System.IntPtr.LeadingZeroCount(System.IntPtr) --> | code and specifications | nothing | none |
| `Log2(nint)` <!-- M:System.IntPtr.Log2(System.IntPtr) --> | code and specifications | `SystemException`: the call's requirements must hold | none |
| `MaxValue` <!-- P:System.IntPtr.MaxValue --> | code and specifications | nothing | none |
| `MinValue` <!-- P:System.IntPtr.MinValue --> | code and specifications | nothing | none |
| `PopCount(nint)` <!-- M:System.IntPtr.PopCount(System.IntPtr) --> | code and specifications | nothing | none |
| `RotateLeft(nint, int)` <!-- M:System.IntPtr.RotateLeft(System.IntPtr,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(nint, int)` <!-- M:System.IntPtr.RotateRight(System.IntPtr,System.Int32) --> | code and specifications | nothing | none |
| `Size` <!-- P:System.IntPtr.Size --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.IntPtr.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrailingZeroCount(nint)` <!-- M:System.IntPtr.TrailingZeroCount(System.IntPtr) --> | code and specifications | nothing | none |

### Math

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(decimal)` <!-- M:System.Math.Abs(System.Decimal) --> | code and specifications | nothing | none |
| `Abs(double)` <!-- M:System.Math.Abs(System.Double) --> | code and specifications | nothing | none |
| `Abs(float)` <!-- M:System.Math.Abs(System.Single) --> | code and specifications | nothing | none |
| `Abs(int)` <!-- M:System.Math.Abs(System.Int32) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Abs(long)` <!-- M:System.Math.Abs(System.Int64) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Abs(nint)` <!-- M:System.Math.Abs(System.IntPtr) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Abs(sbyte)` <!-- M:System.Math.Abs(System.SByte) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Abs(short)` <!-- M:System.Math.Abs(System.Int16) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Acos(double)` <!-- M:System.Math.Acos(System.Double) --> | code and specifications | nothing | none |
| `Asin(double)` <!-- M:System.Math.Asin(System.Double) --> | code and specifications | nothing | none |
| `Atan(double)` <!-- M:System.Math.Atan(System.Double) --> | code and specifications | nothing | none |
| `Atan2(double, double)` <!-- M:System.Math.Atan2(System.Double,System.Double) --> | code and specifications | nothing | none |
| `BigMul(int, int)` <!-- M:System.Math.BigMul(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `BigMul(long, long)` <!-- M:System.Math.BigMul(System.Int64,System.Int64) --> | code and specifications | nothing | none |
| `BigMul(long, long, out long)` <!-- M:System.Math.BigMul(System.Int64,System.Int64,System.Int64@) --> | code only | nothing | The out argument must be a local variable or discard |
| `BigMul(uint, uint)` <!-- M:System.Math.BigMul(System.UInt32,System.UInt32) --> | code and specifications | nothing | none |
| `BigMul(ulong, ulong)` <!-- M:System.Math.BigMul(System.UInt64,System.UInt64) --> | code and specifications | nothing | none |
| `BigMul(ulong, ulong, out ulong)` <!-- M:System.Math.BigMul(System.UInt64,System.UInt64,System.UInt64@) --> | code only | nothing | The out argument must be a local variable or discard |
| `BitDecrement(double)` <!-- M:System.Math.BitDecrement(System.Double) --> | code and specifications | nothing | none |
| `BitIncrement(double)` <!-- M:System.Math.BitIncrement(System.Double) --> | code and specifications | nothing | none |
| `Cbrt(double)` <!-- M:System.Math.Cbrt(System.Double) --> | code and specifications | nothing | none |
| `Ceiling(decimal)` <!-- M:System.Math.Ceiling(System.Decimal) --> | code and specifications | nothing | none |
| `Ceiling(double)` <!-- M:System.Math.Ceiling(System.Double) --> | code and specifications | nothing | none |
| `Clamp(byte, byte, byte)` <!-- M:System.Math.Clamp(System.Byte,System.Byte,System.Byte) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(decimal, decimal, decimal)` <!-- M:System.Math.Clamp(System.Decimal,System.Decimal,System.Decimal) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(double, double, double)` <!-- M:System.Math.Clamp(System.Double,System.Double,System.Double) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(float, float, float)` <!-- M:System.Math.Clamp(System.Single,System.Single,System.Single) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(int, int, int)` <!-- M:System.Math.Clamp(System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(long, long, long)` <!-- M:System.Math.Clamp(System.Int64,System.Int64,System.Int64) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(nint, nint, nint)` <!-- M:System.Math.Clamp(System.IntPtr,System.IntPtr,System.IntPtr) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(nuint, nuint, nuint)` <!-- M:System.Math.Clamp(System.UIntPtr,System.UIntPtr,System.UIntPtr) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(sbyte, sbyte, sbyte)` <!-- M:System.Math.Clamp(System.SByte,System.SByte,System.SByte) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(short, short, short)` <!-- M:System.Math.Clamp(System.Int16,System.Int16,System.Int16) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(uint, uint, uint)` <!-- M:System.Math.Clamp(System.UInt32,System.UInt32,System.UInt32) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(ulong, ulong, ulong)` <!-- M:System.Math.Clamp(System.UInt64,System.UInt64,System.UInt64) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Clamp(ushort, ushort, ushort)` <!-- M:System.Math.Clamp(System.UInt16,System.UInt16,System.UInt16) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `CopySign(double, double)` <!-- M:System.Math.CopySign(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Cos(double)` <!-- M:System.Math.Cos(System.Double) --> | code and specifications | nothing | none |
| `Cosh(double)` <!-- M:System.Math.Cosh(System.Double) --> | code and specifications | nothing | none |
| `DivRem(byte, byte)` <!-- M:System.Math.DivRem(System.Byte,System.Byte) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `DivRem(int, int)` <!-- M:System.Math.DivRem(System.Int32,System.Int32) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `DivRem(int, int, out int)` <!-- M:System.Math.DivRem(System.Int32,System.Int32,System.Int32@) --> | code only | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | The out argument must be a local variable or discard |
| `DivRem(long, long)` <!-- M:System.Math.DivRem(System.Int64,System.Int64) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `DivRem(long, long, out long)` <!-- M:System.Math.DivRem(System.Int64,System.Int64,System.Int64@) --> | code only | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | The out argument must be a local variable or discard |
| `DivRem(nint, nint)` <!-- M:System.Math.DivRem(System.IntPtr,System.IntPtr) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`OverflowException`: the result must fit in its type | none |
| `DivRem(nuint, nuint)` <!-- M:System.Math.DivRem(System.UIntPtr,System.UIntPtr) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `DivRem(sbyte, sbyte)` <!-- M:System.Math.DivRem(System.SByte,System.SByte) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `DivRem(short, short)` <!-- M:System.Math.DivRem(System.Int16,System.Int16) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `DivRem(uint, uint)` <!-- M:System.Math.DivRem(System.UInt32,System.UInt32) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `DivRem(ulong, ulong)` <!-- M:System.Math.DivRem(System.UInt64,System.UInt64) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `DivRem(ushort, ushort)` <!-- M:System.Math.DivRem(System.UInt16,System.UInt16) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `Exp(double)` <!-- M:System.Math.Exp(System.Double) --> | code and specifications | nothing | none |
| `Floor(decimal)` <!-- M:System.Math.Floor(System.Decimal) --> | code and specifications | nothing | none |
| `Floor(double)` <!-- M:System.Math.Floor(System.Double) --> | code and specifications | nothing | none |
| `FusedMultiplyAdd(double, double, double)` <!-- M:System.Math.FusedMultiplyAdd(System.Double,System.Double,System.Double) --> | code and specifications | nothing | none |
| `ILogB(double)` <!-- M:System.Math.ILogB(System.Double) --> | code and specifications | nothing | none |
| `Log(double)` <!-- M:System.Math.Log(System.Double) --> | code and specifications | nothing | none |
| `Log10(double)` <!-- M:System.Math.Log10(System.Double) --> | code and specifications | nothing | none |
| `Log2(double)` <!-- M:System.Math.Log2(System.Double) --> | code and specifications | nothing | none |
| `Max(byte, byte)` <!-- M:System.Math.Max(System.Byte,System.Byte) --> | code and specifications | nothing | none |
| `Max(decimal, decimal)` <!-- M:System.Math.Max(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `Max(double, double)` <!-- M:System.Math.Max(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Max(float, float)` <!-- M:System.Math.Max(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Max(int, int)` <!-- M:System.Math.Max(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `Max(long, long)` <!-- M:System.Math.Max(System.Int64,System.Int64) --> | code and specifications | nothing | none |
| `Max(nint, nint)` <!-- M:System.Math.Max(System.IntPtr,System.IntPtr) --> | code and specifications | nothing | none |
| `Max(nuint, nuint)` <!-- M:System.Math.Max(System.UIntPtr,System.UIntPtr) --> | code and specifications | nothing | none |
| `Max(sbyte, sbyte)` <!-- M:System.Math.Max(System.SByte,System.SByte) --> | code and specifications | nothing | none |
| `Max(short, short)` <!-- M:System.Math.Max(System.Int16,System.Int16) --> | code and specifications | nothing | none |
| `Max(uint, uint)` <!-- M:System.Math.Max(System.UInt32,System.UInt32) --> | code and specifications | nothing | none |
| `Max(ulong, ulong)` <!-- M:System.Math.Max(System.UInt64,System.UInt64) --> | code and specifications | nothing | none |
| `Max(ushort, ushort)` <!-- M:System.Math.Max(System.UInt16,System.UInt16) --> | code and specifications | nothing | none |
| `Min(byte, byte)` <!-- M:System.Math.Min(System.Byte,System.Byte) --> | code and specifications | nothing | none |
| `Min(decimal, decimal)` <!-- M:System.Math.Min(System.Decimal,System.Decimal) --> | code and specifications | nothing | none |
| `Min(double, double)` <!-- M:System.Math.Min(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Min(float, float)` <!-- M:System.Math.Min(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Min(int, int)` <!-- M:System.Math.Min(System.Int32,System.Int32) --> | code and specifications | nothing | none |
| `Min(long, long)` <!-- M:System.Math.Min(System.Int64,System.Int64) --> | code and specifications | nothing | none |
| `Min(nint, nint)` <!-- M:System.Math.Min(System.IntPtr,System.IntPtr) --> | code and specifications | nothing | none |
| `Min(nuint, nuint)` <!-- M:System.Math.Min(System.UIntPtr,System.UIntPtr) --> | code and specifications | nothing | none |
| `Min(sbyte, sbyte)` <!-- M:System.Math.Min(System.SByte,System.SByte) --> | code and specifications | nothing | none |
| `Min(short, short)` <!-- M:System.Math.Min(System.Int16,System.Int16) --> | code and specifications | nothing | none |
| `Min(uint, uint)` <!-- M:System.Math.Min(System.UInt32,System.UInt32) --> | code and specifications | nothing | none |
| `Min(ulong, ulong)` <!-- M:System.Math.Min(System.UInt64,System.UInt64) --> | code and specifications | nothing | none |
| `Min(ushort, ushort)` <!-- M:System.Math.Min(System.UInt16,System.UInt16) --> | code and specifications | nothing | none |
| `Pow(double, double)` <!-- M:System.Math.Pow(System.Double,System.Double) --> | code and specifications | nothing | none |
| `Round(decimal)` <!-- M:System.Math.Round(System.Decimal) --> | code and specifications | nothing | none |
| `Round(decimal, MidpointRounding)` <!-- M:System.Math.Round(System.Decimal,System.MidpointRounding) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..28) and the MidpointRounding mode must be constants |
| `Round(decimal, int)` <!-- M:System.Math.Round(System.Decimal,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits argument must be a constant in 0..28 |
| `Round(decimal, int, MidpointRounding)` <!-- M:System.Math.Round(System.Decimal,System.Int32,System.MidpointRounding) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..28) and the MidpointRounding mode must be constants |
| `Round(double)` <!-- M:System.Math.Round(System.Double) --> | code and specifications | nothing | none |
| `Round(double, MidpointRounding)` <!-- M:System.Math.Round(System.Double,System.MidpointRounding) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The MidpointRounding mode must be a constant |
| `Round(double, int)` <!-- M:System.Math.Round(System.Double,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits argument must be a constant in 0..15 |
| `Round(double, int, MidpointRounding)` <!-- M:System.Math.Round(System.Double,System.Int32,System.MidpointRounding) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..15) and the MidpointRounding mode must be constants |
| `ScaleB(double, int)` <!-- M:System.Math.ScaleB(System.Double,System.Int32) --> | code and specifications | nothing | none |
| `Sign(decimal)` <!-- M:System.Math.Sign(System.Decimal) --> | code and specifications | nothing | none |
| `Sign(double)` <!-- M:System.Math.Sign(System.Double) --> | code and specifications | `ArithmeticException`: the number must not be NaN | none |
| `Sign(float)` <!-- M:System.Math.Sign(System.Single) --> | code and specifications | `ArithmeticException`: the number must not be NaN | none |
| `Sign(int)` <!-- M:System.Math.Sign(System.Int32) --> | code and specifications | nothing | none |
| `Sign(long)` <!-- M:System.Math.Sign(System.Int64) --> | code and specifications | nothing | none |
| `Sign(nint)` <!-- M:System.Math.Sign(System.IntPtr) --> | code and specifications | nothing | none |
| `Sign(sbyte)` <!-- M:System.Math.Sign(System.SByte) --> | code and specifications | nothing | none |
| `Sign(short)` <!-- M:System.Math.Sign(System.Int16) --> | code and specifications | nothing | none |
| `Sin(double)` <!-- M:System.Math.Sin(System.Double) --> | code and specifications | nothing | none |
| `Sinh(double)` <!-- M:System.Math.Sinh(System.Double) --> | code and specifications | nothing | none |
| `Sqrt(double)` <!-- M:System.Math.Sqrt(System.Double) --> | code and specifications | nothing | none |
| `Tan(double)` <!-- M:System.Math.Tan(System.Double) --> | code and specifications | nothing | none |
| `Tanh(double)` <!-- M:System.Math.Tanh(System.Double) --> | code and specifications | nothing | none |
| `Truncate(decimal)` <!-- M:System.Math.Truncate(System.Decimal) --> | code and specifications | nothing | none |
| `Truncate(double)` <!-- M:System.Math.Truncate(System.Double) --> | code and specifications | nothing | none |

### MathF

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(float)` <!-- M:System.MathF.Abs(System.Single) --> | code and specifications | nothing | none |
| `Acos(float)` <!-- M:System.MathF.Acos(System.Single) --> | code and specifications | nothing | none |
| `Asin(float)` <!-- M:System.MathF.Asin(System.Single) --> | code and specifications | nothing | none |
| `Atan(float)` <!-- M:System.MathF.Atan(System.Single) --> | code and specifications | nothing | none |
| `Atan2(float, float)` <!-- M:System.MathF.Atan2(System.Single,System.Single) --> | code and specifications | nothing | none |
| `BitDecrement(float)` <!-- M:System.MathF.BitDecrement(System.Single) --> | code and specifications | nothing | none |
| `BitIncrement(float)` <!-- M:System.MathF.BitIncrement(System.Single) --> | code and specifications | nothing | none |
| `Cbrt(float)` <!-- M:System.MathF.Cbrt(System.Single) --> | code and specifications | nothing | none |
| `Ceiling(float)` <!-- M:System.MathF.Ceiling(System.Single) --> | code and specifications | nothing | none |
| `CopySign(float, float)` <!-- M:System.MathF.CopySign(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Cos(float)` <!-- M:System.MathF.Cos(System.Single) --> | code and specifications | nothing | none |
| `Cosh(float)` <!-- M:System.MathF.Cosh(System.Single) --> | code and specifications | nothing | none |
| `Exp(float)` <!-- M:System.MathF.Exp(System.Single) --> | code and specifications | nothing | none |
| `Floor(float)` <!-- M:System.MathF.Floor(System.Single) --> | code and specifications | nothing | none |
| `FusedMultiplyAdd(float, float, float)` <!-- M:System.MathF.FusedMultiplyAdd(System.Single,System.Single,System.Single) --> | code and specifications | nothing | none |
| `ILogB(float)` <!-- M:System.MathF.ILogB(System.Single) --> | code and specifications | nothing | none |
| `Log(float)` <!-- M:System.MathF.Log(System.Single) --> | code and specifications | nothing | none |
| `Log10(float)` <!-- M:System.MathF.Log10(System.Single) --> | code and specifications | nothing | none |
| `Log2(float)` <!-- M:System.MathF.Log2(System.Single) --> | code and specifications | nothing | none |
| `Max(float, float)` <!-- M:System.MathF.Max(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Min(float, float)` <!-- M:System.MathF.Min(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Pow(float, float)` <!-- M:System.MathF.Pow(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Round(float)` <!-- M:System.MathF.Round(System.Single) --> | code and specifications | nothing | none |
| `Round(float, MidpointRounding)` <!-- M:System.MathF.Round(System.Single,System.MidpointRounding) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The MidpointRounding mode must be a constant |
| `Round(float, int)` <!-- M:System.MathF.Round(System.Single,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits argument must be a constant in 0..6 |
| `Round(float, int, MidpointRounding)` <!-- M:System.MathF.Round(System.Single,System.Int32,System.MidpointRounding) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..6) and the MidpointRounding mode must be constants |
| `ScaleB(float, int)` <!-- M:System.MathF.ScaleB(System.Single,System.Int32) --> | code and specifications | nothing | none |
| `Sign(float)` <!-- M:System.MathF.Sign(System.Single) --> | code and specifications | `ArithmeticException`: the number must not be NaN | none |
| `Sin(float)` <!-- M:System.MathF.Sin(System.Single) --> | code and specifications | nothing | none |
| `Sinh(float)` <!-- M:System.MathF.Sinh(System.Single) --> | code and specifications | nothing | none |
| `Sqrt(float)` <!-- M:System.MathF.Sqrt(System.Single) --> | code and specifications | nothing | none |
| `Tan(float)` <!-- M:System.MathF.Tan(System.Single) --> | code and specifications | nothing | none |
| `Tanh(float)` <!-- M:System.MathF.Tanh(System.Single) --> | code and specifications | nothing | none |
| `Truncate(float)` <!-- M:System.MathF.Truncate(System.Single) --> | code and specifications | nothing | none |

### MemoryExtensions

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `AsMemory(string)` <!-- M:System.MemoryExtensions.AsMemory(System.String) --> | code and specifications | nothing | none |
| `AsMemory(string, int)` <!-- M:System.MemoryExtensions.AsMemory(System.String,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `AsMemory(string, int, int)` <!-- M:System.MemoryExtensions.AsMemory(System.String,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `AsSpan(string)` <!-- M:System.MemoryExtensions.AsSpan(System.String) --> | code and specifications | nothing | none |
| `AsSpan(string, int)` <!-- M:System.MemoryExtensions.AsSpan(System.String,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `AsSpan(string, int, int)` <!-- M:System.MemoryExtensions.AsSpan(System.String,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |

### Nullable<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `GetValueOrDefault()` <!-- M:System.Nullable`1.GetValueOrDefault --> | code and specifications | nothing | none |
| `HasValue` <!-- P:System.Nullable`1.HasValue --> | code and specifications | nothing | none |
| `Value` <!-- P:System.Nullable`1.Value --> | code and specifications | `InvalidOperationException`: the nullable value must have a value | none |
| `explicit operator T(T?)` <!-- M:System.Nullable`1.op_Explicit(System.Nullable{`0})~`0 --> | code and specifications | `InvalidOperationException`: the nullable value must have a value | none |
| `implicit operator T?(T)` <!-- M:System.Nullable`1.op_Implicit(`0)~System.Nullable{`0} --> | code and specifications | nothing | none |
| `new Nullable<T>()` <!-- M:System.Nullable`1.#ctor --> | code and specifications | nothing | none |
| `new Nullable<T>(T)` <!-- M:System.Nullable`1.#ctor(`0) --> | code and specifications | nothing | none |

### Range

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `All` <!-- P:System.Range.All --> | code and specifications | nothing | none |
| `End` <!-- P:System.Range.End --> | code and specifications | nothing | none |
| `Equals(Range)` <!-- M:System.Range.Equals(System.Range) --> | code and specifications | nothing | none |
| `Start` <!-- P:System.Range.Start --> | code and specifications | nothing | none |

### ReadOnlyMemory<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `IsEmpty` <!-- P:System.ReadOnlyMemory`1.IsEmpty --> | code and specifications | nothing | none |
| `Length` <!-- P:System.ReadOnlyMemory`1.Length --> | code and specifications | nothing | none |
| `Slice(int)` <!-- M:System.ReadOnlyMemory`1.Slice(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `Slice(int, int)` <!-- M:System.ReadOnlyMemory`1.Slice(System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `Span` <!-- P:System.ReadOnlyMemory`1.Span --> | code and specifications | nothing | none |

### ReadOnlySpan<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `IsEmpty` <!-- P:System.ReadOnlySpan`1.IsEmpty --> | code and specifications | nothing | none |
| `Length` <!-- P:System.ReadOnlySpan`1.Length --> | code and specifications | nothing | none |
| `Slice(int)` <!-- M:System.ReadOnlySpan`1.Slice(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `Slice(int, int)` <!-- M:System.ReadOnlySpan`1.Slice(System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `this[int]` <!-- P:System.ReadOnlySpan`1.Item(System.Int32) --> | code and specifications | `IndexOutOfRangeException`: the index must be in range | none |

### SByte

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(sbyte)` <!-- M:System.SByte.Equals(System.SByte) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.SByte.GetHashCode --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.SByte.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TryParse(string, IFormatProvider, out sbyte)` <!-- M:System.SByte.TryParse(System.String,System.IFormatProvider,System.SByte@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out sbyte)` <!-- M:System.SByte.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.SByte@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new SByte()` <!-- M:System.SByte.#ctor --> | code and specifications | nothing | none |

### Single

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Abs(float)` <!-- M:System.Single.Abs(System.Single) --> | code and specifications | nothing | none |
| `Acos(float)` <!-- M:System.Single.Acos(System.Single) --> | code and specifications | nothing | none |
| `Asin(float)` <!-- M:System.Single.Asin(System.Single) --> | code and specifications | nothing | none |
| `Atan(float)` <!-- M:System.Single.Atan(System.Single) --> | code and specifications | nothing | none |
| `Atan2(float, float)` <!-- M:System.Single.Atan2(System.Single,System.Single) --> | code and specifications | nothing | none |
| `BitDecrement(float)` <!-- M:System.Single.BitDecrement(System.Single) --> | code and specifications | nothing | none |
| `BitIncrement(float)` <!-- M:System.Single.BitIncrement(System.Single) --> | code and specifications | nothing | none |
| `Cbrt(float)` <!-- M:System.Single.Cbrt(System.Single) --> | code and specifications | nothing | none |
| `Ceiling(float)` <!-- M:System.Single.Ceiling(System.Single) --> | code and specifications | nothing | none |
| `Clamp(float, float, float)` <!-- M:System.Single.Clamp(System.Single,System.Single,System.Single) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `CompareTo(float)` <!-- M:System.Single.CompareTo(System.Single) --> | code and specifications | nothing | none |
| `CopySign(float, float)` <!-- M:System.Single.CopySign(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Cos(float)` <!-- M:System.Single.Cos(System.Single) --> | code and specifications | nothing | none |
| `Cosh(float)` <!-- M:System.Single.Cosh(System.Single) --> | code and specifications | nothing | none |
| `Equals(float)` <!-- M:System.Single.Equals(System.Single) --> | code and specifications | nothing | none |
| `Exp(float)` <!-- M:System.Single.Exp(System.Single) --> | code and specifications | nothing | none |
| `Floor(float)` <!-- M:System.Single.Floor(System.Single) --> | code and specifications | nothing | none |
| `FusedMultiplyAdd(float, float, float)` <!-- M:System.Single.FusedMultiplyAdd(System.Single,System.Single,System.Single) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.Single.GetHashCode --> | code only | nothing | none |
| `Hypot(float, float)` <!-- M:System.Single.Hypot(System.Single,System.Single) --> | code and specifications | nothing | none |
| `ILogB(float)` <!-- M:System.Single.ILogB(System.Single) --> | code and specifications | nothing | none |
| `IsFinite(float)` <!-- M:System.Single.IsFinite(System.Single) --> | code and specifications | nothing | none |
| `IsInfinity(float)` <!-- M:System.Single.IsInfinity(System.Single) --> | code and specifications | nothing | none |
| `IsNaN(float)` <!-- M:System.Single.IsNaN(System.Single) --> | code and specifications | nothing | none |
| `IsNegative(float)` <!-- M:System.Single.IsNegative(System.Single) --> | code and specifications | nothing | none |
| `IsNegativeInfinity(float)` <!-- M:System.Single.IsNegativeInfinity(System.Single) --> | code and specifications | nothing | none |
| `IsNormal(float)` <!-- M:System.Single.IsNormal(System.Single) --> | code and specifications | nothing | none |
| `IsPositiveInfinity(float)` <!-- M:System.Single.IsPositiveInfinity(System.Single) --> | code and specifications | nothing | none |
| `IsSubnormal(float)` <!-- M:System.Single.IsSubnormal(System.Single) --> | code and specifications | nothing | none |
| `Log(float)` <!-- M:System.Single.Log(System.Single) --> | code and specifications | nothing | none |
| `Log10(float)` <!-- M:System.Single.Log10(System.Single) --> | code and specifications | nothing | none |
| `Log2(float)` <!-- M:System.Single.Log2(System.Single) --> | code and specifications | nothing | none |
| `Max(float, float)` <!-- M:System.Single.Max(System.Single,System.Single) --> | code and specifications | nothing | none |
| `MaxNumber(float, float)` <!-- M:System.Single.MaxNumber(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Min(float, float)` <!-- M:System.Single.Min(System.Single,System.Single) --> | code and specifications | nothing | none |
| `MinNumber(float, float)` <!-- M:System.Single.MinNumber(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Pow(float, float)` <!-- M:System.Single.Pow(System.Single,System.Single) --> | code and specifications | nothing | none |
| `Round(float)` <!-- M:System.Single.Round(System.Single) --> | code and specifications | nothing | none |
| `Round(float, MidpointRounding)` <!-- M:System.Single.Round(System.Single,System.MidpointRounding) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The MidpointRounding mode must be a constant |
| `Round(float, int)` <!-- M:System.Single.Round(System.Single,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits argument must be a constant in 0..6 |
| `Round(float, int, MidpointRounding)` <!-- M:System.Single.Round(System.Single,System.Int32,System.MidpointRounding) --> | code and specifications | `ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The digits (0..6) and the MidpointRounding mode must be constants |
| `ScaleB(float, int)` <!-- M:System.Single.ScaleB(System.Single,System.Int32) --> | code and specifications | nothing | none |
| `Sign(float)` <!-- M:System.Single.Sign(System.Single) --> | code and specifications | `ArithmeticException`: the number must not be NaN | none |
| `Sin(float)` <!-- M:System.Single.Sin(System.Single) --> | code and specifications | nothing | none |
| `Sinh(float)` <!-- M:System.Single.Sinh(System.Single) --> | code and specifications | nothing | none |
| `Sqrt(float)` <!-- M:System.Single.Sqrt(System.Single) --> | code and specifications | nothing | none |
| `Tan(float)` <!-- M:System.Single.Tan(System.Single) --> | code and specifications | nothing | none |
| `Tanh(float)` <!-- M:System.Single.Tanh(System.Single) --> | code and specifications | nothing | none |
| `Truncate(float)` <!-- M:System.Single.Truncate(System.Single) --> | code and specifications | nothing | none |
| `new Single()` <!-- M:System.Single.#ctor --> | code and specifications | nothing | none |
| `operator !=(float, float)` <!-- M:System.Single.op_Inequality(System.Single,System.Single) --> | code and specifications | nothing | none |
| `operator <(float, float)` <!-- M:System.Single.op_LessThan(System.Single,System.Single) --> | code and specifications | nothing | none |
| `operator <=(float, float)` <!-- M:System.Single.op_LessThanOrEqual(System.Single,System.Single) --> | code and specifications | nothing | none |
| `operator ==(float, float)` <!-- M:System.Single.op_Equality(System.Single,System.Single) --> | code and specifications | nothing | none |
| `operator >(float, float)` <!-- M:System.Single.op_GreaterThan(System.Single,System.Single) --> | code and specifications | nothing | none |
| `operator >=(float, float)` <!-- M:System.Single.op_GreaterThanOrEqual(System.Single,System.Single) --> | code and specifications | nothing | none |

### String

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Chars` <!-- P:System.String.Chars(System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`IndexOutOfRangeException`: the index must be in range | none |
| `Compare(string, string, StringComparison)` <!-- M:System.String.Compare(System.String,System.String,System.StringComparison) --> | code and specifications | nothing | The StringComparison argument must be the constant StringComparison.Ordinal |
| `CompareOrdinal(string, string)` <!-- M:System.String.CompareOrdinal(System.String,System.String) --> | code and specifications | nothing | none |
| `Concat(ReadOnlySpan<string>)` <!-- M:System.String.Concat(System.ReadOnlySpan{System.String}) --> | code and specifications | `OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Concat(string, string)` <!-- M:System.String.Concat(System.String,System.String) --> | code and specifications | `OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `Concat(string, string, string)` <!-- M:System.String.Concat(System.String,System.String,System.String) --> | code and specifications | `OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `Concat(string, string, string, string)` <!-- M:System.String.Concat(System.String,System.String,System.String,System.String) --> | code and specifications | `OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `Concat(string[])` <!-- M:System.String.Concat(System.String[]) --> | code and specifications | `ArgumentNullException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Contains(char)` <!-- M:System.String.Contains(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Contains(char, StringComparison)` <!-- M:System.String.Contains(System.Char,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `Contains(string)` <!-- M:System.String.Contains(System.String) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null | none |
| `Contains(string, StringComparison)` <!-- M:System.String.Contains(System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `Empty` <!-- F:System.String.Empty --> | code and specifications | nothing | none |
| `EndsWith(char)` <!-- M:System.String.EndsWith(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `EndsWith(string, StringComparison)` <!-- M:System.String.EndsWith(System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `Equals(string)` <!-- M:System.String.Equals(System.String) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Equals(string, StringComparison)` <!-- M:System.String.Equals(System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `Equals(string, string)` <!-- M:System.String.Equals(System.String,System.String) --> | code and specifications | nothing | none |
| `Equals(string, string, StringComparison)` <!-- M:System.String.Equals(System.String,System.String,System.StringComparison) --> | code and specifications | nothing | The StringComparison argument must be the constant StringComparison.Ordinal |
| `IndexOf(char)` <!-- M:System.String.IndexOf(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `IndexOf(char, StringComparison)` <!-- M:System.String.IndexOf(System.Char,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `IndexOf(char, int)` <!-- M:System.String.IndexOf(System.Char,System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `IndexOf(char, int, int)` <!-- M:System.String.IndexOf(System.Char,System.Int32,System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `IndexOf(string, StringComparison)` <!-- M:System.String.IndexOf(System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `IndexOf(string, int, StringComparison)` <!-- M:System.String.IndexOf(System.String,System.Int32,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null<br>`ArgumentOutOfRangeException`: the index must be in range | The StringComparison argument must be the constant StringComparison.Ordinal |
| `IndexOf(string, int, int, StringComparison)` <!-- M:System.String.IndexOf(System.String,System.Int32,System.Int32,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null<br>`ArgumentOutOfRangeException`: the index must be in range | The StringComparison argument must be the constant StringComparison.Ordinal |
| `IsNullOrEmpty(string)` <!-- M:System.String.IsNullOrEmpty(System.String) --> | code and specifications | nothing | none |
| `IsNullOrWhiteSpace(string)` <!-- M:System.String.IsNullOrWhiteSpace(System.String) --> | code and specifications | nothing | none |
| `Join(char, ReadOnlySpan<string>)` <!-- M:System.String.Join(System.Char,System.ReadOnlySpan{System.String}) --> | code and specifications | `OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Join(char, string[])` <!-- M:System.String.Join(System.Char,System.String[]) --> | code and specifications | `ArgumentNullException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Join(string, IEnumerable<string>)` <!-- M:System.String.Join(System.String,System.Collections.Generic.IEnumerable{System.String}) --> | code and specifications | `ArgumentNullException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Join(string, ReadOnlySpan<string>)` <!-- M:System.String.Join(System.String,System.ReadOnlySpan{System.String}) --> | code and specifications | `OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Join(string, string[])` <!-- M:System.String.Join(System.String,System.String[]) --> | code and specifications | `ArgumentNullException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `LastIndexOf(char)` <!-- M:System.String.LastIndexOf(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `LastIndexOf(string, StringComparison)` <!-- M:System.String.LastIndexOf(System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `Length` <!-- P:System.String.Length --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `PadLeft(int)` <!-- M:System.String.PadLeft(System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the call's requirements must hold<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `PadLeft(int, char)` <!-- M:System.String.PadLeft(System.Int32,System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the call's requirements must hold<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `PadRight(int)` <!-- M:System.String.PadRight(System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the call's requirements must hold<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `PadRight(int, char)` <!-- M:System.String.PadRight(System.Int32,System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the call's requirements must hold<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `Replace(char, char)` <!-- M:System.String.Replace(System.Char,System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Replace(string, string)` <!-- M:System.String.Replace(System.String,System.String) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null<br>`ArgumentException`: the number must not be NaN<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | none |
| `Replace(string, string, StringComparison)` <!-- M:System.String.Replace(System.String,System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null<br>`ArgumentException`: the number must not be NaN<br>`OutOfMemoryException` or `OverflowException`: the result must be at most 0x3FFFFFDF chars, the longest string | The StringComparison argument must be the constant StringComparison.Ordinal |
| `StartsWith(char)` <!-- M:System.String.StartsWith(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `StartsWith(string, StringComparison)` <!-- M:System.String.StartsWith(System.String,System.StringComparison) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentNullException`: the argument must not be null | The StringComparison argument must be the constant StringComparison.Ordinal |
| `Substring(int)` <!-- M:System.String.Substring(System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `Substring(int, int)` <!-- M:System.String.Substring(System.Int32,System.Int32) --> | code and specifications | `NullReferenceException`: the receiver must not be null<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `ToLowerInvariant()` <!-- M:System.String.ToLowerInvariant --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `ToUpperInvariant()` <!-- M:System.String.ToUpperInvariant --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Trim()` <!-- M:System.String.Trim --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Trim(char)` <!-- M:System.String.Trim(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `TrimEnd()` <!-- M:System.String.TrimEnd --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `TrimEnd(char)` <!-- M:System.String.TrimEnd(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `TrimStart()` <!-- M:System.String.TrimStart --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `TrimStart(char)` <!-- M:System.String.TrimStart(System.Char) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `implicit operator ReadOnlySpan<char>(string)` <!-- M:System.String.op_Implicit(System.String)~System.ReadOnlySpan{System.Char} --> | code and specifications | nothing | none |
| `operator !=(string, string)` <!-- M:System.String.op_Inequality(System.String,System.String) --> | code and specifications | nothing | none |
| `operator ==(string, string)` <!-- M:System.String.op_Equality(System.String,System.String) --> | code and specifications | nothing | none |

### TimeOnly

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(TimeSpan)` <!-- M:System.TimeOnly.Add(System.TimeSpan) --> | code and specifications | nothing | none |
| `AddHours(double)` <!-- M:System.TimeOnly.AddHours(System.Double) --> | code and specifications | nothing | The offset must be an integral value or an exact finite constant |
| `AddMinutes(double)` <!-- M:System.TimeOnly.AddMinutes(System.Double) --> | code and specifications | nothing | The offset must be an integral value or an exact finite constant |
| `CompareTo(TimeOnly)` <!-- M:System.TimeOnly.CompareTo(System.TimeOnly) --> | code and specifications | nothing | none |
| `CompareTo(object)` <!-- M:System.TimeOnly.CompareTo(System.Object) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `Equals(TimeOnly)` <!-- M:System.TimeOnly.Equals(System.TimeOnly) --> | code and specifications | nothing | none |
| `Equals(object)` <!-- M:System.TimeOnly.Equals(System.Object) --> | code and specifications | nothing | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `FromDateTime(DateTime)` <!-- M:System.TimeOnly.FromDateTime(System.DateTime) --> | code and specifications | nothing | none |
| `FromTimeSpan(TimeSpan)` <!-- M:System.TimeOnly.FromTimeSpan(System.TimeSpan) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `GetHashCode()` <!-- M:System.TimeOnly.GetHashCode --> | code only | nothing | none |
| `Hour` <!-- P:System.TimeOnly.Hour --> | code and specifications | nothing | none |
| `IsBetween(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.IsBetween(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `MaxValue` <!-- P:System.TimeOnly.MaxValue --> | code and specifications | nothing | none |
| `Microsecond` <!-- P:System.TimeOnly.Microsecond --> | code and specifications | nothing | none |
| `Millisecond` <!-- P:System.TimeOnly.Millisecond --> | code and specifications | nothing | none |
| `MinValue` <!-- P:System.TimeOnly.MinValue --> | code and specifications | nothing | none |
| `Minute` <!-- P:System.TimeOnly.Minute --> | code and specifications | nothing | none |
| `Nanosecond` <!-- P:System.TimeOnly.Nanosecond --> | code and specifications | nothing | none |
| `Second` <!-- P:System.TimeOnly.Second --> | code and specifications | nothing | none |
| `Ticks` <!-- P:System.TimeOnly.Ticks --> | code and specifications | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.TimeOnly.ToString(System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `ToString(string, IFormatProvider)` <!-- M:System.TimeOnly.ToString(System.String,System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `ToTimeSpan()` <!-- M:System.TimeOnly.ToTimeSpan --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, DateTimeStyles, out TimeOnly)` <!-- M:System.TimeOnly.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.TimeOnly@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, IFormatProvider, out TimeOnly)` <!-- M:System.TimeOnly.TryParse(System.String,System.IFormatProvider,System.TimeOnly@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParseExact(string, string, IFormatProvider, DateTimeStyles, out TimeOnly)` <!-- M:System.TimeOnly.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.TimeOnly@) --> | code only | nothing | The format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard |
| `new TimeOnly()` <!-- M:System.TimeOnly.#ctor --> | code and specifications | nothing | none |
| `new TimeOnly(int, int)` <!-- M:System.TimeOnly.#ctor(System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new TimeOnly(int, int, int)` <!-- M:System.TimeOnly.#ctor(System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new TimeOnly(int, int, int, int)` <!-- M:System.TimeOnly.#ctor(System.Int32,System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new TimeOnly(int, int, int, int, int)` <!-- M:System.TimeOnly.#ctor(System.Int32,System.Int32,System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the call's requirements must hold | none |
| `new TimeOnly(long)` <!-- M:System.TimeOnly.#ctor(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `operator !=(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_Inequality(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `operator -(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_Subtraction(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `operator <(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_LessThan(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `operator <=(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_LessThanOrEqual(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `operator ==(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_Equality(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `operator >(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_GreaterThan(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |
| `operator >=(TimeOnly, TimeOnly)` <!-- M:System.TimeOnly.op_GreaterThanOrEqual(System.TimeOnly,System.TimeOnly) --> | code and specifications | nothing | none |

### TimeSpan

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(TimeSpan)` <!-- M:System.TimeSpan.Add(System.TimeSpan) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `CompareTo(TimeSpan)` <!-- M:System.TimeSpan.CompareTo(System.TimeSpan) --> | code and specifications | nothing | none |
| `CompareTo(object)` <!-- M:System.TimeSpan.CompareTo(System.Object) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `Days` <!-- P:System.TimeSpan.Days --> | code and specifications | nothing | none |
| `Divide(TimeSpan)` <!-- M:System.TimeSpan.Divide(System.TimeSpan) --> | code and specifications | nothing | none |
| `Divide(double)` <!-- M:System.TimeSpan.Divide(System.Double) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`ArgumentException`: the number must not be NaN | none |
| `Duration()` <!-- M:System.TimeSpan.Duration --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Equals(TimeSpan)` <!-- M:System.TimeSpan.Equals(System.TimeSpan) --> | code and specifications | nothing | none |
| `Equals(object)` <!-- M:System.TimeSpan.Equals(System.Object) --> | code and specifications | nothing | The argument must be a value of the same type or of another known type, or null, not one typed object |
| `FromDays(double)` <!-- M:System.TimeSpan.FromDays(System.Double) --> | code and specifications | `OverflowException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The count must be an integral value or an exact finite constant |
| `FromDays(int)` <!-- M:System.TimeSpan.FromDays(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromDays(int, int, long, long, long, long)` <!-- M:System.TimeSpan.FromDays(System.Int32,System.Int32,System.Int64,System.Int64,System.Int64,System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromHours(double)` <!-- M:System.TimeSpan.FromHours(System.Double) --> | code and specifications | `OverflowException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The count must be an integral value or an exact finite constant |
| `FromHours(int)` <!-- M:System.TimeSpan.FromHours(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromHours(int, long, long, long, long)` <!-- M:System.TimeSpan.FromHours(System.Int32,System.Int64,System.Int64,System.Int64,System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromMicroseconds(double)` <!-- M:System.TimeSpan.FromMicroseconds(System.Double) --> | code and specifications | `OverflowException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The count must be an integral value or an exact finite constant |
| `FromMicroseconds(long)` <!-- M:System.TimeSpan.FromMicroseconds(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromMilliseconds(double)` <!-- M:System.TimeSpan.FromMilliseconds(System.Double) --> | code and specifications | `OverflowException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The count must be an integral value or an exact finite constant |
| `FromMilliseconds(long)` <!-- M:System.TimeSpan.FromMilliseconds(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromMilliseconds(long, long)` <!-- M:System.TimeSpan.FromMilliseconds(System.Int64,System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromMinutes(double)` <!-- M:System.TimeSpan.FromMinutes(System.Double) --> | code and specifications | `OverflowException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The count must be an integral value or an exact finite constant |
| `FromMinutes(long)` <!-- M:System.TimeSpan.FromMinutes(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromMinutes(long, long, long, long)` <!-- M:System.TimeSpan.FromMinutes(System.Int64,System.Int64,System.Int64,System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromSeconds(double)` <!-- M:System.TimeSpan.FromSeconds(System.Double) --> | code and specifications | `OverflowException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The count must be an integral value or an exact finite constant |
| `FromSeconds(long)` <!-- M:System.TimeSpan.FromSeconds(System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromSeconds(long, long, long)` <!-- M:System.TimeSpan.FromSeconds(System.Int64,System.Int64,System.Int64) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `FromTicks(long)` <!-- M:System.TimeSpan.FromTicks(System.Int64) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.TimeSpan.GetHashCode --> | code only | nothing | none |
| `Hours` <!-- P:System.TimeSpan.Hours --> | code and specifications | nothing | none |
| `MaxValue` <!-- F:System.TimeSpan.MaxValue --> | code and specifications | nothing | none |
| `Microseconds` <!-- P:System.TimeSpan.Microseconds --> | code and specifications | nothing | none |
| `Milliseconds` <!-- P:System.TimeSpan.Milliseconds --> | code and specifications | nothing | none |
| `MinValue` <!-- F:System.TimeSpan.MinValue --> | code and specifications | nothing | none |
| `Minutes` <!-- P:System.TimeSpan.Minutes --> | code and specifications | nothing | none |
| `Multiply(double)` <!-- M:System.TimeSpan.Multiply(System.Double) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`ArgumentException`: the number must not be NaN | none |
| `Nanoseconds` <!-- P:System.TimeSpan.Nanoseconds --> | code and specifications | nothing | none |
| `Negate()` <!-- M:System.TimeSpan.Negate --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Seconds` <!-- P:System.TimeSpan.Seconds --> | code and specifications | nothing | none |
| `Subtract(TimeSpan)` <!-- M:System.TimeSpan.Subtract(System.TimeSpan) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `Ticks` <!-- P:System.TimeSpan.Ticks --> | code and specifications | nothing | none |
| `ToString()` <!-- M:System.TimeSpan.ToString --> | code only | nothing | none |
| `ToString(string, IFormatProvider)` <!-- M:System.TimeSpan.ToString(System.String,System.IFormatProvider) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TotalDays` <!-- P:System.TimeSpan.TotalDays --> | code and specifications | nothing | none |
| `TotalHours` <!-- P:System.TimeSpan.TotalHours --> | code and specifications | nothing | none |
| `TotalMicroseconds` <!-- P:System.TimeSpan.TotalMicroseconds --> | code and specifications | nothing | none |
| `TotalMilliseconds` <!-- P:System.TimeSpan.TotalMilliseconds --> | code and specifications | nothing | none |
| `TotalMinutes` <!-- P:System.TimeSpan.TotalMinutes --> | code and specifications | nothing | none |
| `TotalNanoseconds` <!-- P:System.TimeSpan.TotalNanoseconds --> | code and specifications | nothing | none |
| `TotalSeconds` <!-- P:System.TimeSpan.TotalSeconds --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, out TimeSpan)` <!-- M:System.TimeSpan.TryParse(System.String,System.IFormatProvider,System.TimeSpan@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParseExact(string, string, IFormatProvider, TimeSpanStyles, out TimeSpan)` <!-- M:System.TimeSpan.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.TimeSpanStyles,System.TimeSpan@) --> | code only | nothing | The format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard |
| `TryParseExact(string, string, IFormatProvider, out TimeSpan)` <!-- M:System.TimeSpan.TryParseExact(System.String,System.String,System.IFormatProvider,System.TimeSpan@) --> | code only | nothing | The format must be a supported constant specifier, the provider CultureInfo.InvariantCulture, the style None, and the out argument a local variable or discard |
| `Zero` <!-- F:System.TimeSpan.Zero --> | code and specifications | nothing | none |
| `new TimeSpan()` <!-- M:System.TimeSpan.#ctor --> | code and specifications | nothing | none |
| `new TimeSpan(int, int, int)` <!-- M:System.TimeSpan.#ctor(System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `new TimeSpan(int, int, int, int)` <!-- M:System.TimeSpan.#ctor(System.Int32,System.Int32,System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the result must stay inside the valid range of the type | none |
| `new TimeSpan(long)` <!-- M:System.TimeSpan.#ctor(System.Int64) --> | code and specifications | nothing | none |
| `operator !=(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_Inequality(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |
| `operator *(TimeSpan, double)` <!-- M:System.TimeSpan.op_Multiply(System.TimeSpan,System.Double) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`ArgumentException`: the number must not be NaN | none |
| `operator *(double, TimeSpan)` <!-- M:System.TimeSpan.op_Multiply(System.Double,System.TimeSpan) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`ArgumentException`: the number must not be NaN | none |
| `operator +(TimeSpan)` <!-- M:System.TimeSpan.op_UnaryPlus(System.TimeSpan) --> | code and specifications | nothing | none |
| `operator +(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_Addition(System.TimeSpan,System.TimeSpan) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator -(TimeSpan)` <!-- M:System.TimeSpan.op_UnaryNegation(System.TimeSpan) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator -(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_Subtraction(System.TimeSpan,System.TimeSpan) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator /(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_Division(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |
| `operator /(TimeSpan, double)` <!-- M:System.TimeSpan.op_Division(System.TimeSpan,System.Double) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`ArgumentException`: the number must not be NaN | none |
| `operator <(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_LessThan(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |
| `operator <=(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_LessThanOrEqual(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |
| `operator ==(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_Equality(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |
| `operator >(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_GreaterThan(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |
| `operator >=(TimeSpan, TimeSpan)` <!-- M:System.TimeSpan.op_GreaterThanOrEqual(System.TimeSpan,System.TimeSpan) --> | code and specifications | nothing | none |

### UInt128

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(UInt128)` <!-- M:System.UInt128.Equals(System.UInt128) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.UInt128.GetHashCode --> | code only | nothing | none |
| `MaxValue` <!-- P:System.UInt128.MaxValue --> | code and specifications | nothing | none |
| `MinValue` <!-- P:System.UInt128.MinValue --> | code and specifications | nothing | none |
| `One` <!-- P:System.UInt128.One --> | code and specifications | nothing | none |
| `ToString()` <!-- M:System.UInt128.ToString --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.UInt128.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `Zero` <!-- P:System.UInt128.Zero --> | code and specifications | nothing | none |
| `checked explicit operator Int128(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(double)` <!-- M:System.UInt128.op_CheckedExplicit(System.Double)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(float)` <!-- M:System.UInt128.op_CheckedExplicit(System.Single)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(int)` <!-- M:System.UInt128.op_CheckedExplicit(System.Int32)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(long)` <!-- M:System.UInt128.op_CheckedExplicit(System.Int64)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(nint)` <!-- M:System.UInt128.op_CheckedExplicit(System.IntPtr)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(sbyte)` <!-- M:System.UInt128.op_CheckedExplicit(System.SByte)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator UInt128(short)` <!-- M:System.UInt128.op_CheckedExplicit(System.Int16)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator byte(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Byte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator char(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Char --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator int(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator long(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator nint(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.IntPtr --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator nuint(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UIntPtr --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator sbyte(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.SByte --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator short(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.Int16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator uint(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UInt32 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator ulong(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UInt64 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `checked explicit operator ushort(UInt128)` <!-- M:System.UInt128.op_CheckedExplicit(System.UInt128)~System.UInt16 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator Half(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Half --> | code and specifications | nothing | none |
| `explicit operator Int128(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Int128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(decimal)` <!-- M:System.UInt128.op_Explicit(System.Decimal)~System.UInt128 --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator UInt128(double)` <!-- M:System.UInt128.op_Explicit(System.Double)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(float)` <!-- M:System.UInt128.op_Explicit(System.Single)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(int)` <!-- M:System.UInt128.op_Explicit(System.Int32)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(long)` <!-- M:System.UInt128.op_Explicit(System.Int64)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(nint)` <!-- M:System.UInt128.op_Explicit(System.IntPtr)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(sbyte)` <!-- M:System.UInt128.op_Explicit(System.SByte)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator UInt128(short)` <!-- M:System.UInt128.op_Explicit(System.Int16)~System.UInt128 --> | code and specifications | nothing | none |
| `explicit operator byte(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Byte --> | code and specifications | nothing | none |
| `explicit operator char(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Char --> | code and specifications | nothing | none |
| `explicit operator decimal(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Decimal --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `explicit operator double(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Double --> | code and specifications | nothing | none |
| `explicit operator float(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Single --> | code and specifications | nothing | none |
| `explicit operator int(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Int32 --> | code and specifications | nothing | none |
| `explicit operator long(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Int64 --> | code and specifications | nothing | none |
| `explicit operator nint(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.IntPtr --> | code and specifications | nothing | none |
| `explicit operator nuint(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.UIntPtr --> | code and specifications | nothing | none |
| `explicit operator sbyte(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.SByte --> | code and specifications | nothing | none |
| `explicit operator short(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.Int16 --> | code and specifications | nothing | none |
| `explicit operator uint(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.UInt32 --> | code and specifications | nothing | none |
| `explicit operator ulong(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.UInt64 --> | code and specifications | nothing | none |
| `explicit operator ushort(UInt128)` <!-- M:System.UInt128.op_Explicit(System.UInt128)~System.UInt16 --> | code and specifications | nothing | none |
| `implicit operator UInt128(byte)` <!-- M:System.UInt128.op_Implicit(System.Byte)~System.UInt128 --> | code and specifications | nothing | none |
| `implicit operator UInt128(char)` <!-- M:System.UInt128.op_Implicit(System.Char)~System.UInt128 --> | code and specifications | nothing | none |
| `implicit operator UInt128(nuint)` <!-- M:System.UInt128.op_Implicit(System.UIntPtr)~System.UInt128 --> | code and specifications | nothing | none |
| `implicit operator UInt128(uint)` <!-- M:System.UInt128.op_Implicit(System.UInt32)~System.UInt128 --> | code and specifications | nothing | none |
| `implicit operator UInt128(ulong)` <!-- M:System.UInt128.op_Implicit(System.UInt64)~System.UInt128 --> | code and specifications | nothing | none |
| `implicit operator UInt128(ushort)` <!-- M:System.UInt128.op_Implicit(System.UInt16)~System.UInt128 --> | code and specifications | nothing | none |
| `op_CheckedDecrement(UInt128)` <!-- M:System.UInt128.op_CheckedDecrement(System.UInt128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `op_CheckedIncrement(UInt128)` <!-- M:System.UInt128.op_CheckedIncrement(System.UInt128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator !=(UInt128, UInt128)` <!-- M:System.UInt128.op_Inequality(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator %(UInt128, UInt128)` <!-- M:System.UInt128.op_Modulus(System.UInt128,System.UInt128) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`SystemException`: the divisor must not be zero | none |
| `operator &(UInt128, UInt128)` <!-- M:System.UInt128.op_BitwiseAnd(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator *(UInt128, UInt128)` <!-- M:System.UInt128.op_Multiply(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator +(UInt128)` <!-- M:System.UInt128.op_UnaryPlus(System.UInt128) --> | code and specifications | nothing | none |
| `operator +(UInt128, UInt128)` <!-- M:System.UInt128.op_Addition(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator ++(UInt128)` <!-- M:System.UInt128.op_Increment(System.UInt128) --> | code and specifications | nothing | none |
| `operator -(UInt128)` <!-- M:System.UInt128.op_UnaryNegation(System.UInt128) --> | code and specifications | nothing | none |
| `operator -(UInt128, UInt128)` <!-- M:System.UInt128.op_Subtraction(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator --(UInt128)` <!-- M:System.UInt128.op_Decrement(System.UInt128) --> | code and specifications | nothing | none |
| `operator /(UInt128, UInt128)` <!-- M:System.UInt128.op_Division(System.UInt128,System.UInt128) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`SystemException`: the divisor must not be zero | none |
| `operator <(UInt128, UInt128)` <!-- M:System.UInt128.op_LessThan(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator <=(UInt128, UInt128)` <!-- M:System.UInt128.op_LessThanOrEqual(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator ==(UInt128, UInt128)` <!-- M:System.UInt128.op_Equality(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator >(UInt128, UInt128)` <!-- M:System.UInt128.op_GreaterThan(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator >=(UInt128, UInt128)` <!-- M:System.UInt128.op_GreaterThanOrEqual(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator \|(UInt128, UInt128)` <!-- M:System.UInt128.op_BitwiseOr(System.UInt128,System.UInt128) --> | code and specifications | nothing | none |
| `operator checked *(UInt128, UInt128)` <!-- M:System.UInt128.op_CheckedMultiply(System.UInt128,System.UInt128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked +(UInt128, UInt128)` <!-- M:System.UInt128.op_CheckedAddition(System.UInt128,System.UInt128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked -(UInt128)` <!-- M:System.UInt128.op_CheckedUnaryNegation(System.UInt128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked -(UInt128, UInt128)` <!-- M:System.UInt128.op_CheckedSubtraction(System.UInt128,System.UInt128) --> | code and specifications | `OverflowException`: the result must fit in its type | none |
| `operator checked /(UInt128, UInt128)` <!-- M:System.UInt128.op_CheckedDivision(System.UInt128,System.UInt128) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero<br>`SystemException`: the divisor must not be zero | none |

### UInt16

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ushort)` <!-- M:System.UInt16.Equals(System.UInt16) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.UInt16.GetHashCode --> | code only | nothing | none |
| `ToString()` <!-- M:System.UInt16.ToString --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.UInt16.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TryParse(string, IFormatProvider, out ushort)` <!-- M:System.UInt16.TryParse(System.String,System.IFormatProvider,System.UInt16@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out ushort)` <!-- M:System.UInt16.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt16@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new UInt16()` <!-- M:System.UInt16.#ctor --> | code and specifications | nothing | none |

### UInt32

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `BigMul(uint, uint)` <!-- M:System.UInt32.BigMul(System.UInt32,System.UInt32) --> | code and specifications | nothing | none |
| `Clamp(uint, uint, uint)` <!-- M:System.UInt32.Clamp(System.UInt32,System.UInt32,System.UInt32) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Equals(uint)` <!-- M:System.UInt32.Equals(System.UInt32) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.UInt32.GetHashCode --> | code only | nothing | none |
| `IsEvenInteger(uint)` <!-- M:System.UInt32.IsEvenInteger(System.UInt32) --> | code and specifications | nothing | none |
| `IsOddInteger(uint)` <!-- M:System.UInt32.IsOddInteger(System.UInt32) --> | code and specifications | nothing | none |
| `IsPow2(uint)` <!-- M:System.UInt32.IsPow2(System.UInt32) --> | code and specifications | nothing | none |
| `LeadingZeroCount(uint)` <!-- M:System.UInt32.LeadingZeroCount(System.UInt32) --> | code and specifications | nothing | none |
| `Log2(uint)` <!-- M:System.UInt32.Log2(System.UInt32) --> | code and specifications | nothing | none |
| `Max(uint, uint)` <!-- M:System.UInt32.Max(System.UInt32,System.UInt32) --> | code and specifications | nothing | none |
| `Min(uint, uint)` <!-- M:System.UInt32.Min(System.UInt32,System.UInt32) --> | code and specifications | nothing | none |
| `PopCount(uint)` <!-- M:System.UInt32.PopCount(System.UInt32) --> | code and specifications | nothing | none |
| `RotateLeft(uint, int)` <!-- M:System.UInt32.RotateLeft(System.UInt32,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(uint, int)` <!-- M:System.UInt32.RotateRight(System.UInt32,System.Int32) --> | code and specifications | nothing | none |
| `Sign(uint)` <!-- M:System.UInt32.Sign(System.UInt32) --> | code and specifications | nothing | none |
| `ToString()` <!-- M:System.UInt32.ToString --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.UInt32.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrailingZeroCount(uint)` <!-- M:System.UInt32.TrailingZeroCount(System.UInt32) --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, out uint)` <!-- M:System.UInt32.TryParse(System.String,System.IFormatProvider,System.UInt32@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out uint)` <!-- M:System.UInt32.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt32@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new UInt32()` <!-- M:System.UInt32.#ctor --> | code and specifications | nothing | none |

### UInt64

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `BigMul(ulong, ulong)` <!-- M:System.UInt64.BigMul(System.UInt64,System.UInt64) --> | code and specifications | nothing | none |
| `Clamp(ulong, ulong, ulong)` <!-- M:System.UInt64.Clamp(System.UInt64,System.UInt64,System.UInt64) --> | code and specifications | `ArgumentException`: the minimum must not be greater than the maximum | none |
| `Equals(ulong)` <!-- M:System.UInt64.Equals(System.UInt64) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.UInt64.GetHashCode --> | code only | nothing | none |
| `IsEvenInteger(ulong)` <!-- M:System.UInt64.IsEvenInteger(System.UInt64) --> | code and specifications | nothing | none |
| `IsOddInteger(ulong)` <!-- M:System.UInt64.IsOddInteger(System.UInt64) --> | code and specifications | nothing | none |
| `IsPow2(ulong)` <!-- M:System.UInt64.IsPow2(System.UInt64) --> | code and specifications | nothing | none |
| `LeadingZeroCount(ulong)` <!-- M:System.UInt64.LeadingZeroCount(System.UInt64) --> | code and specifications | nothing | none |
| `Log2(ulong)` <!-- M:System.UInt64.Log2(System.UInt64) --> | code and specifications | nothing | none |
| `Max(ulong, ulong)` <!-- M:System.UInt64.Max(System.UInt64,System.UInt64) --> | code and specifications | nothing | none |
| `Min(ulong, ulong)` <!-- M:System.UInt64.Min(System.UInt64,System.UInt64) --> | code and specifications | nothing | none |
| `PopCount(ulong)` <!-- M:System.UInt64.PopCount(System.UInt64) --> | code and specifications | nothing | none |
| `RotateLeft(ulong, int)` <!-- M:System.UInt64.RotateLeft(System.UInt64,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(ulong, int)` <!-- M:System.UInt64.RotateRight(System.UInt64,System.Int32) --> | code and specifications | nothing | none |
| `Sign(ulong)` <!-- M:System.UInt64.Sign(System.UInt64) --> | code and specifications | nothing | none |
| `ToString()` <!-- M:System.UInt64.ToString --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.UInt64.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrailingZeroCount(ulong)` <!-- M:System.UInt64.TrailingZeroCount(System.UInt64) --> | code and specifications | nothing | none |
| `TryParse(string, IFormatProvider, out ulong)` <!-- M:System.UInt64.TryParse(System.String,System.IFormatProvider,System.UInt64@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `TryParse(string, NumberStyles, IFormatProvider, out ulong)` <!-- M:System.UInt64.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt64@) --> | code only | nothing | The provider must be CultureInfo.InvariantCulture, a NumberStyles the constant NumberStyles.Integer (or NumberStyles.Number for decimal), a DateTimeStyles/TimeSpanStyles None, and the out argument a local variable or discard |
| `new UInt64()` <!-- M:System.UInt64.#ctor --> | code and specifications | nothing | none |

### UIntPtr

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `DivRem(nuint, nuint)` <!-- M:System.UIntPtr.DivRem(System.UIntPtr,System.UIntPtr) --> | code and specifications | `DivideByZeroException`: the divisor must not be zero | none |
| `Equals(nuint)` <!-- M:System.UIntPtr.Equals(System.UIntPtr) --> | code and specifications | nothing | none |
| `GetHashCode()` <!-- M:System.UIntPtr.GetHashCode --> | code only | nothing | none |
| `IsEvenInteger(nuint)` <!-- M:System.UIntPtr.IsEvenInteger(System.UIntPtr) --> | code and specifications | nothing | none |
| `IsOddInteger(nuint)` <!-- M:System.UIntPtr.IsOddInteger(System.UIntPtr) --> | code and specifications | nothing | none |
| `IsPow2(nuint)` <!-- M:System.UIntPtr.IsPow2(System.UIntPtr) --> | code and specifications | nothing | none |
| `LeadingZeroCount(nuint)` <!-- M:System.UIntPtr.LeadingZeroCount(System.UIntPtr) --> | code and specifications | nothing | none |
| `Log2(nuint)` <!-- M:System.UIntPtr.Log2(System.UIntPtr) --> | code and specifications | nothing | none |
| `MaxValue` <!-- P:System.UIntPtr.MaxValue --> | code and specifications | nothing | none |
| `MinValue` <!-- P:System.UIntPtr.MinValue --> | code and specifications | nothing | none |
| `PopCount(nuint)` <!-- M:System.UIntPtr.PopCount(System.UIntPtr) --> | code and specifications | nothing | none |
| `RotateLeft(nuint, int)` <!-- M:System.UIntPtr.RotateLeft(System.UIntPtr,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(nuint, int)` <!-- M:System.UIntPtr.RotateRight(System.UIntPtr,System.Int32) --> | code and specifications | nothing | none |
| `Size` <!-- P:System.UIntPtr.Size --> | code and specifications | nothing | none |
| `ToString()` <!-- M:System.UIntPtr.ToString --> | code only | nothing | none |
| `ToString(IFormatProvider)` <!-- M:System.UIntPtr.ToString(System.IFormatProvider) --> | code and specifications | nothing | The provider must be CultureInfo.InvariantCulture and any format specifier must be a constant supported by the model |
| `TrailingZeroCount(nuint)` <!-- M:System.UIntPtr.TrailingZeroCount(System.UIntPtr) --> | code and specifications | nothing | none |

### ValueTuple

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple)` <!-- M:System.ValueTuple.Equals(System.ValueTuple) --> | code and specifications | nothing | none |
| `new ValueTuple()` <!-- M:System.ValueTuple.#ctor --> | code and specifications | nothing | none |

### ValueTuple<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T>)` <!-- M:System.ValueTuple`1.Equals(System.ValueTuple{`0}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`1.Item1 --> | code and specifications | nothing | none |
| `new ValueTuple<T>()` <!-- M:System.ValueTuple`1.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T>(T)` <!-- M:System.ValueTuple`1.#ctor(`0) --> | code and specifications | nothing | none |

### ValueTuple<T1, T2>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T1, T2>)` <!-- M:System.ValueTuple`2.Equals(System.ValueTuple{`0,`1}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`2.Item1 --> | code and specifications | nothing | none |
| `Item2` <!-- F:System.ValueTuple`2.Item2 --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2>()` <!-- M:System.ValueTuple`2.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2>(T1, T2)` <!-- M:System.ValueTuple`2.#ctor(`0,`1) --> | code and specifications | nothing | none |

### ValueTuple<T1, T2, T3>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T1, T2, T3>)` <!-- M:System.ValueTuple`3.Equals(System.ValueTuple{`0,`1,`2}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`3.Item1 --> | code and specifications | nothing | none |
| `Item2` <!-- F:System.ValueTuple`3.Item2 --> | code and specifications | nothing | none |
| `Item3` <!-- F:System.ValueTuple`3.Item3 --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3>()` <!-- M:System.ValueTuple`3.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3>(T1, T2, T3)` <!-- M:System.ValueTuple`3.#ctor(`0,`1,`2) --> | code and specifications | nothing | none |

### ValueTuple<T1, T2, T3, T4>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T1, T2, T3, T4>)` <!-- M:System.ValueTuple`4.Equals(System.ValueTuple{`0,`1,`2,`3}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`4.Item1 --> | code and specifications | nothing | none |
| `Item2` <!-- F:System.ValueTuple`4.Item2 --> | code and specifications | nothing | none |
| `Item3` <!-- F:System.ValueTuple`4.Item3 --> | code and specifications | nothing | none |
| `Item4` <!-- F:System.ValueTuple`4.Item4 --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4>()` <!-- M:System.ValueTuple`4.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4>(T1, T2, T3, T4)` <!-- M:System.ValueTuple`4.#ctor(`0,`1,`2,`3) --> | code and specifications | nothing | none |

### ValueTuple<T1, T2, T3, T4, T5>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T1, T2, T3, T4, T5>)` <!-- M:System.ValueTuple`5.Equals(System.ValueTuple{`0,`1,`2,`3,`4}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`5.Item1 --> | code and specifications | nothing | none |
| `Item2` <!-- F:System.ValueTuple`5.Item2 --> | code and specifications | nothing | none |
| `Item3` <!-- F:System.ValueTuple`5.Item3 --> | code and specifications | nothing | none |
| `Item4` <!-- F:System.ValueTuple`5.Item4 --> | code and specifications | nothing | none |
| `Item5` <!-- F:System.ValueTuple`5.Item5 --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4, T5>()` <!-- M:System.ValueTuple`5.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4, T5>(T1, T2, T3, T4, T5)` <!-- M:System.ValueTuple`5.#ctor(`0,`1,`2,`3,`4) --> | code and specifications | nothing | none |

### ValueTuple<T1, T2, T3, T4, T5, T6>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T1, T2, T3, T4, T5, T6>)` <!-- M:System.ValueTuple`6.Equals(System.ValueTuple{`0,`1,`2,`3,`4,`5}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`6.Item1 --> | code and specifications | nothing | none |
| `Item2` <!-- F:System.ValueTuple`6.Item2 --> | code and specifications | nothing | none |
| `Item3` <!-- F:System.ValueTuple`6.Item3 --> | code and specifications | nothing | none |
| `Item4` <!-- F:System.ValueTuple`6.Item4 --> | code and specifications | nothing | none |
| `Item5` <!-- F:System.ValueTuple`6.Item5 --> | code and specifications | nothing | none |
| `Item6` <!-- F:System.ValueTuple`6.Item6 --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4, T5, T6>()` <!-- M:System.ValueTuple`6.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4, T5, T6>(T1, T2, T3, T4, T5, T6)` <!-- M:System.ValueTuple`6.#ctor(`0,`1,`2,`3,`4,`5) --> | code and specifications | nothing | none |

### ValueTuple<T1, T2, T3, T4, T5, T6, T7>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(ValueTuple<T1, T2, T3, T4, T5, T6, T7>)` <!-- M:System.ValueTuple`7.Equals(System.ValueTuple{`0,`1,`2,`3,`4,`5,`6}) --> | code and specifications | nothing | none |
| `Item1` <!-- F:System.ValueTuple`7.Item1 --> | code and specifications | nothing | none |
| `Item2` <!-- F:System.ValueTuple`7.Item2 --> | code and specifications | nothing | none |
| `Item3` <!-- F:System.ValueTuple`7.Item3 --> | code and specifications | nothing | none |
| `Item4` <!-- F:System.ValueTuple`7.Item4 --> | code and specifications | nothing | none |
| `Item5` <!-- F:System.ValueTuple`7.Item5 --> | code and specifications | nothing | none |
| `Item6` <!-- F:System.ValueTuple`7.Item6 --> | code and specifications | nothing | none |
| `Item7` <!-- F:System.ValueTuple`7.Item7 --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4, T5, T6, T7>()` <!-- M:System.ValueTuple`7.#ctor --> | code and specifications | nothing | none |
| `new ValueTuple<T1, T2, T3, T4, T5, T6, T7>(T1, T2, T3, T4, T5, T6, T7)` <!-- M:System.ValueTuple`7.#ctor(`0,`1,`2,`3,`4,`5,`6) --> | code and specifications | nothing | none |

### ValueType

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(object)` <!-- M:System.ValueType.Equals(System.Object) --> | code and specifications | nothing | The receiver must be a value of a struct type (the lowerer follows its structural equality, or refuses it) |

## System.Collections.Generic

### EqualityComparer<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Equals(T, T)` <!-- M:System.Collections.Generic.EqualityComparer`1.Equals(`0,`0) --> | code and specifications | nothing | The receiver must be EqualityComparer<T>.Default itself |

### IReadOnlyCollection<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Generic.IReadOnlyCollection`1.Count --> | code only | nothing | none |

### KeyValuePair<T1, T2>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Key` <!-- P:System.Collections.Generic.KeyValuePair`2.Key --> | code only | nothing | none |
| `Value` <!-- P:System.Collections.Generic.KeyValuePair`2.Value --> | code only | nothing | none |
| `new KeyValuePair<T1, T2>()` <!-- M:System.Collections.Generic.KeyValuePair`2.#ctor --> | code and specifications | nothing | none |
| `new KeyValuePair<T1, T2>(T1, T2)` <!-- M:System.Collections.Generic.KeyValuePair`2.#ctor(`0,`1) --> | code and specifications | nothing | none |

## System.Collections.Immutable

### IImmutableQueue<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `IsEmpty` <!-- P:System.Collections.Immutable.IImmutableQueue`1.IsEmpty --> | code only | nothing | none |

### IImmutableStack<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `IsEmpty` <!-- P:System.Collections.Immutable.IImmutableStack`1.IsEmpty --> | code only | nothing | none |

### ImmutableArray

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Create<T>()` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1 --> | code and specifications | nothing | none |
| `Create<T>(ReadOnlySpan<T>)` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1(System.ReadOnlySpan{``0}) --> | code and specifications | nothing | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Create<T>(T)` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1(``0) --> | code and specifications | nothing | none |
| `Create<T>(T, T)` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1(``0,``0) --> | code and specifications | nothing | none |
| `Create<T>(T, T, T)` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1(``0,``0,``0) --> | code and specifications | nothing | none |
| `Create<T>(T, T, T, T)` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1(``0,``0,``0,``0) --> | code and specifications | nothing | none |
| `Create<T>(T[])` <!-- M:System.Collections.Immutable.ImmutableArray.Create``1(``0[]) --> | code and specifications | nothing | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `CreateRange<T>(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableArray.CreateRange``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null<br>`OutOfMemoryException` or `OverflowException`: the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `ToImmutableArray<T>(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableArray.ToImmutableArray``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`OutOfMemoryException` or `OverflowException`: the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |

### ImmutableArray<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.Add(`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`OutOfMemoryException` or `OverflowException`: the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items | none |
| `AddRange(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableArray`1.AddRange(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null<br>`OutOfMemoryException` or `OverflowException`: the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `AddRange(ImmutableArray<T>)` <!-- M:System.Collections.Immutable.ImmutableArray`1.AddRange(System.Collections.Immutable.ImmutableArray{`0}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`OutOfMemoryException` or `OverflowException`: the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items | none |
| `AsMemory()` <!-- M:System.Collections.Immutable.ImmutableArray`1.AsMemory --> | code and specifications | nothing | none |
| `AsSpan()` <!-- M:System.Collections.Immutable.ImmutableArray`1.AsSpan --> | code and specifications | nothing | none |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableArray`1.Clear --> | code and specifications | nothing | none |
| `Contains(T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.Contains(`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Empty` <!-- F:System.Collections.Immutable.ImmutableArray`1.Empty --> | code and specifications | nothing | none |
| `IndexOf(T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.IndexOf(`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Insert(int, T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.Insert(System.Int32,`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`ArgumentOutOfRangeException`: the index must be in range<br>`OutOfMemoryException` or `OverflowException`: the result must hold at most `Array.MaxLength` (0x7FFFFFC7) items | none |
| `IsDefault` <!-- P:System.Collections.Immutable.ImmutableArray`1.IsDefault --> | code and specifications | nothing | none |
| `IsDefaultOrEmpty` <!-- P:System.Collections.Immutable.ImmutableArray`1.IsDefaultOrEmpty --> | code and specifications | nothing | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableArray`1.IsEmpty --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `LastIndexOf(T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.LastIndexOf(`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Length` <!-- P:System.Collections.Immutable.ImmutableArray`1.Length --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Remove(T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.Remove(`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `RemoveAt(int)` <!-- M:System.Collections.Immutable.ImmutableArray`1.RemoveAt(System.Int32) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `RemoveRange(int, int)` <!-- M:System.Collections.Immutable.ImmutableArray`1.RemoveRange(System.Int32,System.Int32) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `SetItem(int, T)` <!-- M:System.Collections.Immutable.ImmutableArray`1.SetItem(System.Int32,`0) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `Slice(int, int)` <!-- M:System.Collections.Immutable.ImmutableArray`1.Slice(System.Int32,System.Int32) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`ArgumentOutOfRangeException`: the index must be in range | none |
| `new ImmutableArray<T>()` <!-- M:System.Collections.Immutable.ImmutableArray`1.#ctor --> | code and specifications | nothing | none |
| `operator !=(ImmutableArray<T>, ImmutableArray<T>)` <!-- M:System.Collections.Immutable.ImmutableArray`1.op_Inequality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0}) --> | code and specifications | nothing | One operand must be default (the default check) |
| `operator ==(ImmutableArray<T>, ImmutableArray<T>)` <!-- M:System.Collections.Immutable.ImmutableArray`1.op_Equality(System.Collections.Immutable.ImmutableArray{`0},System.Collections.Immutable.ImmutableArray{`0}) --> | code and specifications | nothing | One operand must be default (the default check) |
| `this[int]` <!-- P:System.Collections.Immutable.ImmutableArray`1.Item(System.Int32) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one<br>`IndexOutOfRangeException`: the index must be in range | none |

### ImmutableArray<T>.Builder

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Immutable.ImmutableArray`1.Builder.Count --> | code only | nothing | none |

### ImmutableArray<T>.Enumerator

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Current` <!-- P:System.Collections.Immutable.ImmutableArray`1.Enumerator.Current --> | code only | nothing | none |

### ImmutableDictionary

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Create<T1, T2>()` <!-- M:System.Collections.Immutable.ImmutableDictionary.Create``2 --> | code and specifications | nothing | none |
| `GetValueOrDefault<T1, T2>(IImmutableDictionary<T1, T2>, T1)` <!-- M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `GetValueOrDefault<T1, T2>(IImmutableDictionary<T1, T2>, T1, T2)` <!-- M:System.Collections.Immutable.ImmutableDictionary.GetValueOrDefault``2(System.Collections.Immutable.IImmutableDictionary{``0,``1},``0,``1) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |

### ImmutableDictionary<T1, T2>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(T1, T2)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.Add(`0,`1) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`ArgumentException`: the key must not already be in the dictionary | none |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `ContainsKey(T1)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.ContainsKey(`0) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | none |
| `Count` <!-- P:System.Collections.Immutable.ImmutableDictionary`2.Count --> | code and specifications | nothing | none |
| `Empty` <!-- F:System.Collections.Immutable.ImmutableDictionary`2.Empty --> | code and specifications | nothing | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableDictionary`2.IsEmpty --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Remove(T1)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.Remove(`0) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | none |
| `RemoveRange(IEnumerable<T1>)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.RemoveRange(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `SetItem(T1, T2)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.SetItem(`0,`1) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | none |
| `SetItems(IEnumerable<KeyValuePair<T1, T2>>)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.SetItems(System.Collections.Generic.IEnumerable{System.Collections.Generic.KeyValuePair{`0,`1}}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `TryGetValue(T1, out T2)` <!-- M:System.Collections.Immutable.ImmutableDictionary`2.TryGetValue(`0,`1@) --> | code only | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | The out argument must be a local variable or discard |
| `this[T1]` <!-- P:System.Collections.Immutable.ImmutableDictionary`2.Item(`0) --> | code and specifications | `KeyNotFoundException`: the key must be in the dictionary<br>`ArgumentNullException`: the argument must not be null | none |

### ImmutableDictionary<T1, T2>.Builder

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Immutable.ImmutableDictionary`2.Builder.Count --> | code only | nothing | none |

### ImmutableHashSet

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Create<T>()` <!-- M:System.Collections.Immutable.ImmutableHashSet.Create``1 --> | code and specifications | nothing | none |

### ImmutableHashSet<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(T)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Add(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Contains(T)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Contains(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Count` <!-- P:System.Collections.Immutable.ImmutableHashSet`1.Count --> | code and specifications | nothing | none |
| `Empty` <!-- F:System.Collections.Immutable.ImmutableHashSet`1.Empty --> | code and specifications | nothing | none |
| `Except(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Except(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `Intersect(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Intersect(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableHashSet`1.IsEmpty --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `IsProperSubsetOf(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSubsetOf(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `IsProperSupersetOf(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.IsProperSupersetOf(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `IsSubsetOf(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.IsSubsetOf(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `IsSupersetOf(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.IsSupersetOf(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `Overlaps(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Overlaps(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `Remove(T)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Remove(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `SetEquals(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.SetEquals(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `SymmetricExcept(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.SymmetricExcept(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `Union(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableHashSet`1.Union(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`NullReferenceException`: the receiver must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |

### ImmutableHashSet<T>.Builder

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Immutable.ImmutableHashSet`1.Builder.Count --> | code only | nothing | none |

### ImmutableList

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Create<T>()` <!-- M:System.Collections.Immutable.ImmutableList.Create``1 --> | code and specifications | nothing | none |
| `Create<T>(ReadOnlySpan<T>)` <!-- M:System.Collections.Immutable.ImmutableList.Create``1(System.ReadOnlySpan{``0}) --> | code and specifications | nothing | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `Create<T>(T)` <!-- M:System.Collections.Immutable.ImmutableList.Create``1(``0) --> | code and specifications | nothing | none |
| `Create<T>(T[])` <!-- M:System.Collections.Immutable.ImmutableList.Create``1(``0[]) --> | code and specifications | `ArgumentNullException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b])) |
| `CreateRange<T>(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableList.CreateRange``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `IndexOf<T>(IImmutableList<T>, T)` <!-- M:System.Collections.Immutable.ImmutableList.IndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0) --> | code and specifications | `ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `LastIndexOf<T>(IImmutableList<T>, T)` <!-- M:System.Collections.Immutable.ImmutableList.LastIndexOf``1(System.Collections.Immutable.IImmutableList{``0},``0) --> | code and specifications | `ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `ToImmutableList<T>(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableList.ToImmutableList``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |

### ImmutableList<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(T)` <!-- M:System.Collections.Immutable.ImmutableList`1.Add(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `AddRange(IEnumerable<T>)` <!-- M:System.Collections.Immutable.ImmutableList`1.AddRange(System.Collections.Generic.IEnumerable{`0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableList`1.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Contains(T)` <!-- M:System.Collections.Immutable.ImmutableList`1.Contains(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Count` <!-- P:System.Collections.Immutable.ImmutableList`1.Count --> | code and specifications | nothing | none |
| `Empty` <!-- F:System.Collections.Immutable.ImmutableList`1.Empty --> | code and specifications | nothing | none |
| `GetRange(int, int)` <!-- M:System.Collections.Immutable.ImmutableList`1.GetRange(System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `IndexOf(T)` <!-- M:System.Collections.Immutable.ImmutableList`1.IndexOf(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Insert(int, T)` <!-- M:System.Collections.Immutable.ImmutableList`1.Insert(System.Int32,`0) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableList`1.IsEmpty --> | code and specifications | nothing | none |
| `Remove(T)` <!-- M:System.Collections.Immutable.ImmutableList`1.Remove(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `RemoveAt(int)` <!-- M:System.Collections.Immutable.ImmutableList`1.RemoveAt(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `RemoveRange(int, int)` <!-- M:System.Collections.Immutable.ImmutableList`1.RemoveRange(System.Int32,System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `Reverse()` <!-- M:System.Collections.Immutable.ImmutableList`1.Reverse --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `SetItem(int, T)` <!-- M:System.Collections.Immutable.ImmutableList`1.SetItem(System.Int32,`0) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |
| `this[int]` <!-- P:System.Collections.Immutable.ImmutableList`1.Item(System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range | none |

### ImmutableList<T>.Builder

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Immutable.ImmutableList`1.Builder.Count --> | code only | nothing | none |

### ImmutableList<T>.Enumerator

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Current` <!-- P:System.Collections.Immutable.ImmutableList`1.Enumerator.Current --> | code only | nothing | none |

### ImmutableQueue<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableQueue`1.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Dequeue()` <!-- M:System.Collections.Immutable.ImmutableQueue`1.Dequeue --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the receiver must not be null | none |
| `Empty` <!-- P:System.Collections.Immutable.ImmutableQueue`1.Empty --> | code and specifications | nothing | none |
| `Enqueue(T)` <!-- M:System.Collections.Immutable.ImmutableQueue`1.Enqueue(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableQueue`1.IsEmpty --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Peek()` <!-- M:System.Collections.Immutable.ImmutableQueue`1.Peek --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the receiver must not be null | none |

### ImmutableSortedDictionary<T1, T2>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(T1, T2)` <!-- M:System.Collections.Immutable.ImmutableSortedDictionary`2.Add(`0,`1) --> | code and specifications | `ArgumentException`: the key must not already be in the dictionary<br>`NullReferenceException`: the receiver must not be null | none |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableSortedDictionary`2.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `ContainsKey(T1)` <!-- M:System.Collections.Immutable.ImmutableSortedDictionary`2.ContainsKey(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Count` <!-- P:System.Collections.Immutable.ImmutableSortedDictionary`2.Count --> | code and specifications | nothing | none |
| `Empty` <!-- F:System.Collections.Immutable.ImmutableSortedDictionary`2.Empty --> | code and specifications | nothing | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableSortedDictionary`2.IsEmpty --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Remove(T1)` <!-- M:System.Collections.Immutable.ImmutableSortedDictionary`2.Remove(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `SetItem(T1, T2)` <!-- M:System.Collections.Immutable.ImmutableSortedDictionary`2.SetItem(`0,`1) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `TryGetValue(T1, out T2)` <!-- M:System.Collections.Immutable.ImmutableSortedDictionary`2.TryGetValue(`0,`1@) --> | code only | `NullReferenceException`: the receiver must not be null | The out argument must be a local variable or discard |
| `this[T1]` <!-- P:System.Collections.Immutable.ImmutableSortedDictionary`2.Item(`0) --> | code and specifications | `KeyNotFoundException`: the key must be in the dictionary | none |

### ImmutableSortedDictionary<T1, T2>.Builder

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Immutable.ImmutableSortedDictionary`2.Builder.Count --> | code only | nothing | none |

### ImmutableSortedSet<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Add(T)` <!-- M:System.Collections.Immutable.ImmutableSortedSet`1.Add(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableSortedSet`1.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Contains(T)` <!-- M:System.Collections.Immutable.ImmutableSortedSet`1.Contains(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Count` <!-- P:System.Collections.Immutable.ImmutableSortedSet`1.Count --> | code and specifications | nothing | none |
| `Empty` <!-- F:System.Collections.Immutable.ImmutableSortedSet`1.Empty --> | code and specifications | nothing | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableSortedSet`1.IsEmpty --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Max` <!-- P:System.Collections.Immutable.ImmutableSortedSet`1.Max --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Min` <!-- P:System.Collections.Immutable.ImmutableSortedSet`1.Min --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Remove(T)` <!-- M:System.Collections.Immutable.ImmutableSortedSet`1.Remove(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `TryGetValue(T, out T)` <!-- M:System.Collections.Immutable.ImmutableSortedSet`1.TryGetValue(`0,`0@) --> | code only | `NullReferenceException`: the receiver must not be null | The out argument must be a local variable or discard |

### ImmutableSortedSet<T>.Builder

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Count` <!-- P:System.Collections.Immutable.ImmutableSortedSet`1.Builder.Count --> | code only | nothing | none |

### ImmutableStack<T>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Clear()` <!-- M:System.Collections.Immutable.ImmutableStack`1.Clear --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Empty` <!-- P:System.Collections.Immutable.ImmutableStack`1.Empty --> | code and specifications | nothing | none |
| `IsEmpty` <!-- P:System.Collections.Immutable.ImmutableStack`1.IsEmpty --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |
| `Peek()` <!-- M:System.Collections.Immutable.ImmutableStack`1.Peek --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the receiver must not be null | none |
| `Pop()` <!-- M:System.Collections.Immutable.ImmutableStack`1.Pop --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the receiver must not be null | none |
| `Push(T)` <!-- M:System.Collections.Immutable.ImmutableStack`1.Push(`0) --> | code and specifications | `NullReferenceException`: the receiver must not be null | none |

## System.Linq

### Enumerable

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `All<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.All``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Any<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Any<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.Any``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Append<T>(IEnumerable<T>, T)` <!-- M:System.Linq.Enumerable.Append``1(System.Collections.Generic.IEnumerable{``0},``0) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Concat<T>(IEnumerable<T>, IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Concat``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |
| `Count<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Count<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.Count``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Distinct<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Distinct``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `ElementAt<T>(IEnumerable<T>, int)` <!-- M:System.Linq.Enumerable.ElementAt``1(System.Collections.Generic.IEnumerable{``0},System.Int32) --> | code and specifications | `ArgumentOutOfRangeException`: the index must be in range<br>`ArgumentNullException`: the argument must not be null | none |
| `ElementAtOrDefault<T>(IEnumerable<T>, int)` <!-- M:System.Linq.Enumerable.ElementAtOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Int32) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `First<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.First``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `First<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.First``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `FirstOrDefault<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.FirstOrDefault``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `FirstOrDefault<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.FirstOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `GroupBy<T1, T2>(IEnumerable<T1>, Func<T1, T2>)` <!-- M:System.Linq.Enumerable.GroupBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | The groups must be consumed at once by Any or All |
| `Last<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Last``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Last<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.Last``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `LastOrDefault<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.LastOrDefault``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `LastOrDefault<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.LastOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Max(IEnumerable<int>)` <!-- M:System.Linq.Enumerable.Max(System.Collections.Generic.IEnumerable{System.Int32}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Max(IEnumerable<long>)` <!-- M:System.Linq.Enumerable.Max(System.Collections.Generic.IEnumerable{System.Int64}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Max<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Max``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Max<T>(IEnumerable<T>, Func<T, int>)` <!-- M:System.Linq.Enumerable.Max``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int32}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Max<T>(IEnumerable<T>, Func<T, long>)` <!-- M:System.Linq.Enumerable.Max``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int64}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Min(IEnumerable<int>)` <!-- M:System.Linq.Enumerable.Min(System.Collections.Generic.IEnumerable{System.Int32}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Min(IEnumerable<long>)` <!-- M:System.Linq.Enumerable.Min(System.Collections.Generic.IEnumerable{System.Int64}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Min<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Min``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Min<T>(IEnumerable<T>, Func<T, int>)` <!-- M:System.Linq.Enumerable.Min``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int32}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Min<T>(IEnumerable<T>, Func<T, long>)` <!-- M:System.Linq.Enumerable.Min``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int64}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Order<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Order``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Order<T>(IEnumerable<T>, IComparer<T>)` <!-- M:System.Linq.Enumerable.Order``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | The comparer must be StringComparer.Ordinal |
| `OrderBy<T1, T2>(IEnumerable<T1>, Func<T1, T2>)` <!-- M:System.Linq.Enumerable.OrderBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `OrderBy<T1, T2>(IEnumerable<T1>, Func<T1, T2>, IComparer<T2>)` <!-- M:System.Linq.Enumerable.OrderBy``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | The comparer must be StringComparer.Ordinal |
| `OrderByDescending<T1, T2>(IEnumerable<T1>, Func<T1, T2>)` <!-- M:System.Linq.Enumerable.OrderByDescending``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `OrderByDescending<T1, T2>(IEnumerable<T1>, Func<T1, T2>, IComparer<T2>)` <!-- M:System.Linq.Enumerable.OrderByDescending``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | The comparer must be StringComparer.Ordinal |
| `OrderDescending<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.OrderDescending``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `OrderDescending<T>(IEnumerable<T>, IComparer<T>)` <!-- M:System.Linq.Enumerable.OrderDescending``1(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IComparer{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | The comparer must be StringComparer.Ordinal |
| `Prepend<T>(IEnumerable<T>, T)` <!-- M:System.Linq.Enumerable.Prepend``1(System.Collections.Generic.IEnumerable{``0},``0) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Reverse<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Reverse``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Select<T1, T2>(IEnumerable<T1>, Func<T1, T2>)` <!-- M:System.Linq.Enumerable.Select``2(System.Collections.Generic.IEnumerable{``0},System.Func{``0,``1}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Single<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.Single``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Single<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.Single``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `SingleOrDefault<T>(IEnumerable<T>)` <!-- M:System.Linq.Enumerable.SingleOrDefault``1(System.Collections.Generic.IEnumerable{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `SingleOrDefault<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.SingleOrDefault``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Skip<T>(IEnumerable<T>, int)` <!-- M:System.Linq.Enumerable.Skip``1(System.Collections.Generic.IEnumerable{``0},System.Int32) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Sum(IEnumerable<int>)` <!-- M:System.Linq.Enumerable.Sum(System.Collections.Generic.IEnumerable{System.Int32}) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Sum(IEnumerable<long>)` <!-- M:System.Linq.Enumerable.Sum(System.Collections.Generic.IEnumerable{System.Int64}) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Sum<T>(IEnumerable<T>, Func<T, int>)` <!-- M:System.Linq.Enumerable.Sum``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int32}) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Sum<T>(IEnumerable<T>, Func<T, long>)` <!-- M:System.Linq.Enumerable.Sum``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Int64}) --> | code and specifications | `OverflowException`: the result must fit in its type<br>`InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `Take<T>(IEnumerable<T>, int)` <!-- M:System.Linq.Enumerable.Take``1(System.Collections.Generic.IEnumerable{``0},System.Int32) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | none |
| `ThenBy<T1, T2>(IOrderedEnumerable<T1>, Func<T1, T2>)` <!-- M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | It must be called on the OrderBy itself |
| `ThenBy<T1, T2>(IOrderedEnumerable<T1>, Func<T1, T2>, IComparer<T2>)` <!-- M:System.Linq.Enumerable.ThenBy``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | It must be called on the OrderBy itself, and the comparer must be StringComparer.Ordinal |
| `ThenByDescending<T1, T2>(IOrderedEnumerable<T1>, Func<T1, T2>)` <!-- M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | It must be called on the OrderBy itself |
| `ThenByDescending<T1, T2>(IOrderedEnumerable<T1>, Func<T1, T2>, IComparer<T2>)` <!-- M:System.Linq.Enumerable.ThenByDescending``2(System.Linq.IOrderedEnumerable{``0},System.Func{``0,``1},System.Collections.Generic.IComparer{``1}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | It must be called on the OrderBy itself, and the comparer must be StringComparer.Ordinal |
| `Where<T>(IEnumerable<T>, Func<T, bool>)` <!-- M:System.Linq.Enumerable.Where``1(System.Collections.Generic.IEnumerable{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `ArgumentNullException`: the argument must not be null | none |
| `Zip<T1, T2>(IEnumerable<T1>, IEnumerable<T2>)` <!-- M:System.Linq.Enumerable.Zip``2(System.Collections.Generic.IEnumerable{``0},System.Collections.Generic.IEnumerable{``1}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`ArgumentNullException`: the argument must not be null | A collection argument must be an ImmutableArray<T>, ImmutableList<T>, ImmutableHashSet<T> or ImmutableDictionary<TKey, TValue>, or a LINQ query over one |

### IGrouping<T1, T2>

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `Key` <!-- P:System.Linq.IGrouping`2.Key --> | code only | nothing | none |

### ImmutableArrayExtensions

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `All<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.All``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Any<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.Any``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Any<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.Any``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `ElementAt<T>(ImmutableArray<T>, int)` <!-- M:System.Linq.ImmutableArrayExtensions.ElementAt``1(System.Collections.Immutable.ImmutableArray{``0},System.Int32) --> | code and specifications | `IndexOutOfRangeException`: the index must be in range<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `ElementAtOrDefault<T>(ImmutableArray<T>, int)` <!-- M:System.Linq.ImmutableArrayExtensions.ElementAtOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Int32) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `First<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.First``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `First<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.First``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `FirstOrDefault<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.FirstOrDefault``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `FirstOrDefault<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.FirstOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Last<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.Last``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Last<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.Last``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `LastOrDefault<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.LastOrDefault``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `LastOrDefault<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.LastOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Select<T1, T2>(ImmutableArray<T1>, Func<T1, T2>)` <!-- M:System.Linq.ImmutableArrayExtensions.Select``2(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,``1}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Single<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.Single``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Single<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.Single``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `SingleOrDefault<T>(ImmutableArray<T>)` <!-- M:System.Linq.ImmutableArrayExtensions.SingleOrDefault``1(System.Collections.Immutable.ImmutableArray{``0}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `SingleOrDefault<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.SingleOrDefault``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `InvalidOperationException`: the index or key must be valid<br>`NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |
| `Where<T>(ImmutableArray<T>, Func<T, bool>)` <!-- M:System.Linq.ImmutableArrayExtensions.Where``1(System.Collections.Immutable.ImmutableArray{``0},System.Func{``0,System.Boolean}) --> | code and specifications | `NullReferenceException`: the immutable array must not be the default (uninitialized) one | none |

## System.Numerics

### BitOperations

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `IsPow2(int)` <!-- M:System.Numerics.BitOperations.IsPow2(System.Int32) --> | code and specifications | nothing | none |
| `IsPow2(long)` <!-- M:System.Numerics.BitOperations.IsPow2(System.Int64) --> | code and specifications | nothing | none |
| `IsPow2(nint)` <!-- M:System.Numerics.BitOperations.IsPow2(System.IntPtr) --> | code and specifications | nothing | none |
| `IsPow2(nuint)` <!-- M:System.Numerics.BitOperations.IsPow2(System.UIntPtr) --> | code and specifications | nothing | none |
| `IsPow2(uint)` <!-- M:System.Numerics.BitOperations.IsPow2(System.UInt32) --> | code and specifications | nothing | none |
| `IsPow2(ulong)` <!-- M:System.Numerics.BitOperations.IsPow2(System.UInt64) --> | code and specifications | nothing | none |
| `LeadingZeroCount(nuint)` <!-- M:System.Numerics.BitOperations.LeadingZeroCount(System.UIntPtr) --> | code and specifications | nothing | none |
| `LeadingZeroCount(uint)` <!-- M:System.Numerics.BitOperations.LeadingZeroCount(System.UInt32) --> | code and specifications | nothing | none |
| `LeadingZeroCount(ulong)` <!-- M:System.Numerics.BitOperations.LeadingZeroCount(System.UInt64) --> | code and specifications | nothing | none |
| `Log2(nuint)` <!-- M:System.Numerics.BitOperations.Log2(System.UIntPtr) --> | code and specifications | nothing | none |
| `Log2(uint)` <!-- M:System.Numerics.BitOperations.Log2(System.UInt32) --> | code and specifications | nothing | none |
| `Log2(ulong)` <!-- M:System.Numerics.BitOperations.Log2(System.UInt64) --> | code and specifications | nothing | none |
| `PopCount(nuint)` <!-- M:System.Numerics.BitOperations.PopCount(System.UIntPtr) --> | code and specifications | nothing | none |
| `PopCount(uint)` <!-- M:System.Numerics.BitOperations.PopCount(System.UInt32) --> | code and specifications | nothing | none |
| `PopCount(ulong)` <!-- M:System.Numerics.BitOperations.PopCount(System.UInt64) --> | code and specifications | nothing | none |
| `RotateLeft(nuint, int)` <!-- M:System.Numerics.BitOperations.RotateLeft(System.UIntPtr,System.Int32) --> | code and specifications | nothing | none |
| `RotateLeft(uint, int)` <!-- M:System.Numerics.BitOperations.RotateLeft(System.UInt32,System.Int32) --> | code and specifications | nothing | none |
| `RotateLeft(ulong, int)` <!-- M:System.Numerics.BitOperations.RotateLeft(System.UInt64,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(nuint, int)` <!-- M:System.Numerics.BitOperations.RotateRight(System.UIntPtr,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(uint, int)` <!-- M:System.Numerics.BitOperations.RotateRight(System.UInt32,System.Int32) --> | code and specifications | nothing | none |
| `RotateRight(ulong, int)` <!-- M:System.Numerics.BitOperations.RotateRight(System.UInt64,System.Int32) --> | code and specifications | nothing | none |
| `RoundUpToPowerOf2(nuint)` <!-- M:System.Numerics.BitOperations.RoundUpToPowerOf2(System.UIntPtr) --> | code and specifications | nothing | none |
| `RoundUpToPowerOf2(uint)` <!-- M:System.Numerics.BitOperations.RoundUpToPowerOf2(System.UInt32) --> | code and specifications | nothing | none |
| `RoundUpToPowerOf2(ulong)` <!-- M:System.Numerics.BitOperations.RoundUpToPowerOf2(System.UInt64) --> | code and specifications | nothing | none |
| `TrailingZeroCount(int)` <!-- M:System.Numerics.BitOperations.TrailingZeroCount(System.Int32) --> | code and specifications | nothing | none |
| `TrailingZeroCount(long)` <!-- M:System.Numerics.BitOperations.TrailingZeroCount(System.Int64) --> | code and specifications | nothing | none |
| `TrailingZeroCount(nint)` <!-- M:System.Numerics.BitOperations.TrailingZeroCount(System.IntPtr) --> | code and specifications | nothing | none |
| `TrailingZeroCount(nuint)` <!-- M:System.Numerics.BitOperations.TrailingZeroCount(System.UIntPtr) --> | code and specifications | nothing | none |
| `TrailingZeroCount(uint)` <!-- M:System.Numerics.BitOperations.TrailingZeroCount(System.UInt32) --> | code and specifications | nothing | none |
| `TrailingZeroCount(ulong)` <!-- M:System.Numerics.BitOperations.TrailingZeroCount(System.UInt64) --> | code and specifications | nothing | none |

## System.Text.RegularExpressions

### Regex

| Member | Where | Can throw | Condition |
| --- | --- | --- | --- |
| `InfiniteMatchTimeout` <!-- F:System.Text.RegularExpressions.Regex.InfiniteMatchTimeout --> | code only | nothing | none |
| `IsMatch(ReadOnlySpan<char>, string)` <!-- M:System.Text.RegularExpressions.Regex.IsMatch(System.ReadOnlySpan{System.Char},System.String) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The pattern (and options) must be constants the regex model supports |
| `IsMatch(ReadOnlySpan<char>, string, RegexOptions)` <!-- M:System.Text.RegularExpressions.Regex.IsMatch(System.ReadOnlySpan{System.Char},System.String,System.Text.RegularExpressions.RegexOptions) --> | code and specifications | `ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The pattern (and options) must be constants the regex model supports |
| `IsMatch(string)` <!-- M:System.Text.RegularExpressions.Regex.IsMatch(System.String) --> | code and specifications | `ArgumentNullException`: the argument must not be null | The receiver must be a [GeneratedRegex] method or property, or a static readonly field, with a pattern the regex model supports |
| `IsMatch(string, string)` <!-- M:System.Text.RegularExpressions.Regex.IsMatch(System.String,System.String) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The pattern (and options) must be constants the regex model supports |
| `IsMatch(string, string, RegexOptions)` <!-- M:System.Text.RegularExpressions.Regex.IsMatch(System.String,System.String,System.Text.RegularExpressions.RegexOptions) --> | code and specifications | `ArgumentNullException`: the argument must not be null<br>`ArgumentException`: refused otherwise: the analyzer accepts only arguments that cannot throw this<br>`ArgumentOutOfRangeException`: refused otherwise: the analyzer accepts only arguments that cannot throw this | The pattern (and options) must be constants the regex model supports |
