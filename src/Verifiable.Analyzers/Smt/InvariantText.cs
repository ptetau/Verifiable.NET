using System;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// What the analyzer may state about an invariant-culture <c>TryParse</c> on a constant text, and the text an invariant
/// <c>ToString</c> gives for a constant value (#227). The analyzer runs on whatever runtime hosts the compiler, which may
/// not be the one the program runs on (.NET Framework in some IDE and MSBuild hosts, or a newer .NET), so it never asks the
/// host's own parser or formatter. Each method here is plain code over a narrow grammar whose result was compared with
/// .NET 8, 9, 10 and 11 (in UTC and two other time zones); any other text is <see cref="ParseFold.Unknown"/>, and the
/// caller falls back to the symbolic model, which states only what every runtime agrees on.
/// Left out on purpose: hour 24 (.NET 11 reads "24:00" as midnight of the next day, .NET 8 to 10 reject it), dates without a
/// year (they take the current year), date-times without an offset parsed as a DateTimeOffset (they take the local zone),
/// thousands separators other than strict groups of three, trailing signs, a trailing NUL, white space other than ASCII, more than 28 significant digits,
/// and the Guid quirks ("+" or "0x" inside a group) that every runtime accepts but that are easy to get wrong.
/// </summary>
internal static class InvariantText
{
    internal enum ParseFold
    {
        Unknown,
        Fails,
        Parses,
    }

    // ---- shared helpers

    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

    private static bool IsHexDigit(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static bool IsAsciiWhite(char c) => c is >= '\t' and <= '\r' or ' ';

    /// <summary>
    /// Empty, or only white space (the <c>char.IsWhiteSpace</c> set, the same on .NET 8 to 11) and NUL: no number, date, time,
    /// time span or Guid parses from it on any runtime.
    /// </summary>
    internal static bool IsBlank(string text)
    {
        foreach (var c in text)
        {
            if (c != '\0' && !CfgSsaLowerer.IsUnicodeWhiteSpace(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// <paramref name="shape"/> spells the text: <c>9</c> is one ASCII digit, any other character itself. The digits are
    /// returned in order as one string.
    /// </summary>
    private static bool MatchShape(string text, string shape, out string digits)
    {
        digits = string.Empty;
        if (text.Length != shape.Length)
        {
            return false;
        }

        var sb = new StringBuilder(shape.Length);
        for (var i = 0; i < shape.Length; i++)
        {
            if (shape[i] == '9')
            {
                if (!IsAsciiDigit(text[i]))
                {
                    return false;
                }

                sb.Append(text[i]);
            }
            else if (text[i] != shape[i])
            {
                return false;
            }
        }

        digits = sb.ToString();
        return true;
    }

    private static int Num(string digits, int start, int length) =>
        int.Parse(digits.Substring(start, length), NumberStyles.None, CultureInfo.InvariantCulture);

    private static long TimeOfDayTicks(int hour, int minute, int second, long fraction) =>
        hour * CalendarArithmetic.TicksPerHour + minute * CalendarArithmetic.TicksPerMinute + second * CalendarArithmetic.TicksPerSecond + fraction;

    // ---- decimal

    /// <summary>
    /// <c>decimal.TryParse(text, NumberStyles.Number or Integer, CultureInfo.InvariantCulture, out d)</c>. Folded: ASCII white
    /// space, an optional leading sign, digits, and (for Number) strict thousands groups ("1,234,567") and a point followed by
    /// digits, with at most 28 significant digits and 28 decimals, so the value and its scale are exact. A text with no ASCII
    /// digit fails.
    /// </summary>
    internal static ParseFold FoldDecimal(string text, bool allowPoint, out decimal value)
    {
        value = 0m;
        if (IsBlank(text))
        {
            return ParseFold.Fails;
        }

        var anyDigit = false;
        foreach (var c in text)
        {
            anyDigit |= IsAsciiDigit(c);
        }

        if (!anyDigit)
        {
            return ParseFold.Fails;
        }

        var i = 0;
        var end = text.Length;
        while (i < end && IsAsciiWhite(text[i])) i++;
        while (end > i && IsAsciiWhite(text[end - 1])) end--;
        var negative = false;
        if (i < end && text[i] is '+' or '-')
        {
            negative = text[i] == '-';
            i++;
        }

        var intStart = i;
        while (i < end && IsAsciiDigit(text[i])) i++;
        var intDigits = text.Substring(intStart, i - intStart);

        // Number allows thousands separators: folded only in strict groups of three after one to three digits ("1,234").
        if (allowPoint && intDigits.Length is >= 1 and <= 3)
        {
            while (i < end && text[i] == ',')
            {
                if (i + 4 > end || !IsAsciiDigit(text[i + 1]) || !IsAsciiDigit(text[i + 2]) || !IsAsciiDigit(text[i + 3]) ||
                    (i + 4 < end && IsAsciiDigit(text[i + 4])))
                {
                    return ParseFold.Unknown;
                }

                intDigits += text.Substring(i + 1, 3);
                i += 4;
            }
        }
        var fracDigits = string.Empty;
        if (allowPoint && i < end && text[i] == '.')
        {
            i++;
            var fracStart = i;
            while (i < end && IsAsciiDigit(text[i])) i++;
            fracDigits = text.Substring(fracStart, i - fracStart);
            if (fracDigits.Length == 0)
            {
                return ParseFold.Unknown;
            }
        }

        if (i != end || intDigits.Length == 0 || fracDigits.Length > 28)
        {
            return ParseFold.Unknown;
        }

        var all = (intDigits + fracDigits).TrimStart('0');
        if (all.Length > 28)
        {
            return ParseFold.Unknown;
        }

        var mantissa = all.Length == 0 ? BigInteger.Zero : BigInteger.Parse(all, NumberStyles.None, CultureInfo.InvariantCulture);
        var mask = (BigInteger)uint.MaxValue;
        value = new decimal(
            (int)(uint)(mantissa & mask),
            (int)(uint)((mantissa >> 32) & mask),
            (int)(uint)((mantissa >> 64) & mask),
            negative,
            (byte)fracDigits.Length);
        return ParseFold.Parses;
    }

    /// <summary>The sign, the digits and the scale of a decimal, read from its bits.</summary>
    private static (bool Negative, BigInteger Mantissa, int Scale) Split(decimal value)
    {
        var bits = decimal.GetBits(value);
        var mantissa = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        return (bits[3] < 0, mantissa, (bits[3] >> 16) & 0xFF);
    }

    /// <summary>
    /// <c>decimal.ToString("F<paramref name="digits"/>", CultureInfo.InvariantCulture)</c>: rounded half away from zero, no
    /// group separators, and a minus sign only when the rounded value is not zero ("-0.001" gives "0.00").
    /// </summary>
    internal static string FormatDecimalFixed(decimal value, int digits)
    {
        var (negative, mantissa, scale) = Split(value);
        BigInteger rounded;
        if (scale <= digits)
        {
            rounded = mantissa * BigInteger.Pow(10, digits - scale);
        }
        else
        {
            var div = BigInteger.Pow(10, scale - digits);
            rounded = BigInteger.DivRem(mantissa, div, out var rem);
            if (rem * 2 >= div)
            {
                rounded += 1;
            }
        }

        var text = rounded.ToString(CultureInfo.InvariantCulture);
        if (digits > 0)
        {
            text = text.PadLeft(digits + 1, '0');
            text = text.Substring(0, text.Length - digits) + "." + text.Substring(text.Length - digits);
        }

        return negative && !rounded.IsZero ? "-" + text : text;
    }

    /// <summary>
    /// <c>decimal.ToString(CultureInfo.InvariantCulture)</c>: every digit of the mantissa with the point at the scale, so the
    /// trailing zeros show; zero has no sign.
    /// </summary>
    internal static string FormatDecimalGeneral(decimal value)
    {
        var (negative, mantissa, scale) = Split(value);
        var text = mantissa.ToString(CultureInfo.InvariantCulture);
        if (scale > 0)
        {
            text = text.PadLeft(scale + 1, '0');
            text = text.Substring(0, text.Length - scale) + "." + text.Substring(text.Length - scale);
        }

        return negative && !mantissa.IsZero ? "-" + text : text;
    }

    // ---- Guid (held as the 128-bit number its "N" text spells)

    private const string GuidD = "hhhhhhhh-hhhh-hhhh-hhhh-hhhhhhhhhhhh";

    private static bool MatchGuidShape(string text, string shape, out BigInteger value)
    {
        value = BigInteger.Zero;
        if (text.Length != shape.Length)
        {
            return false;
        }

        var sb = new StringBuilder("0", 33);
        for (var i = 0; i < shape.Length; i++)
        {
            if (shape[i] == 'h')
            {
                if (!IsHexDigit(text[i]))
                {
                    return false;
                }

                sb.Append(text[i]);
            }
            else if (text[i] != shape[i])
            {
                return false;
            }
        }

        value = BigInteger.Parse(sb.ToString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return true;
    }

    private static string GuidShape(char format) => format switch
    {
        'N' => new string('h', 32),
        'D' => GuidD,
        'B' => "{" + GuidD + "}",
        'P' => "(" + GuidD + ")",
        _ => string.Empty,
    };

    /// <summary>
    /// <c>Guid.TryParse(text, out g)</c> (<paramref name="exactFormat"/> null) or <c>Guid.TryParseExact(text, format, out g)</c>.
    /// Folded: the exact "N", "D", "B" or "P" shape, hex digits only, no white space. A text with fewer than 11 hex digits
    /// fails (even the shortest "X" text, <c>{0x0,0x0,0x0,{0x0,...}}</c>, has 22).
    /// </summary>
    internal static ParseFold FoldGuid(string text, string? exactFormat, out BigInteger value)
    {
        value = BigInteger.Zero;
        var hexDigits = 0;
        foreach (var c in text)
        {
            if (IsHexDigit(c)) hexDigits++;
        }

        if (hexDigits < 11)
        {
            return ParseFold.Fails;
        }

        var formats = exactFormat is null ? "NDBP" : exactFormat is "N" or "D" or "B" or "P" ? exactFormat : string.Empty;
        foreach (var f in formats)
        {
            if (MatchGuidShape(text, GuidShape(f), out value))
            {
                return ParseFold.Parses;
            }
        }

        value = BigInteger.Zero;
        return ParseFold.Unknown;
    }

    /// <summary><c>Guid.ToString(format)</c> for "D", "N", "B" and "P": lower-case hex digits.</summary>
    internal static string FormatGuid(BigInteger value, char format)
    {
        var hex = value.ToString("x32", CultureInfo.InvariantCulture);
        hex = hex.Substring(hex.Length - 32);
        if (format == 'N')
        {
            return hex;
        }

        var d = $"{hex.Substring(0, 8)}-{hex.Substring(8, 4)}-{hex.Substring(12, 4)}-{hex.Substring(16, 4)}-{hex.Substring(20, 12)}";
        return format switch
        {
            'B' => "{" + d + "}",
            'P' => "(" + d + ")",
            _ => d,
        };
    }

    // ---- dates and times

    private static bool TryDate(string digits, int yearAt, int monthAt, int dayAt, out int dayNumber) =>
        CalendarArithmetic.TryComputeDayNumber(Num(digits, yearAt, 4), Num(digits, monthAt, 2), Num(digits, dayAt, 2), out dayNumber);

    /// <summary>Hours 00 to 23 (never 24), minutes and seconds 00 to 59.</summary>
    private static bool TryTime(string digits, int at, bool seconds, int fractionDigits, out long ticks)
    {
        ticks = 0;
        var h = Num(digits, at, 2);
        var m = Num(digits, at + 2, 2);
        var s = seconds ? Num(digits, at + 4, 2) : 0;
        if (h > 23 || m > 59 || s > 59)
        {
            return false;
        }

        long fraction = fractionDigits == 0 ? 0 : Num(digits, at + 6, fractionDigits);
        for (var k = fractionDigits; k < 7; k++) fraction *= 10;
        ticks = TimeOfDayTicks(h, m, s, fraction);
        return true;
    }

    /// <summary>
    /// <c>DateOnly.TryParse(text, CultureInfo.InvariantCulture, [DateTimeStyles.None,] out d)</c> (<paramref name="exactFormat"/>
    /// null) or <c>TryParseExact</c> with "O", "o", "yyyy-MM-dd", "MM/dd/yyyy" or "d". Folded: the shape of the format (or, for
    /// TryParse, "yyyy-MM-dd" or "MM/dd/yyyy") holding a real date.
    /// </summary>
    internal static ParseFold FoldDateOnly(string text, string? exactFormat, out int dayNumber)
    {
        dayNumber = 0;
        if (IsBlank(text))
        {
            return ParseFold.Fails;
        }

        var iso = exactFormat is null or "O" or "o" or "yyyy-MM-dd";
        var us = exactFormat is null or "MM/dd/yyyy" or "d";
        if (iso && MatchShape(text, "9999-99-99", out var d1) && TryDate(d1, 0, 4, 6, out dayNumber))
        {
            return ParseFold.Parses;
        }

        if (us && MatchShape(text, "99/99/9999", out var d2) && TryDate(d2, 4, 0, 2, out dayNumber))
        {
            return ParseFold.Parses;
        }

        dayNumber = 0;
        return ParseFold.Unknown;
    }

    /// <summary>
    /// <c>TimeOnly.TryParse(text, CultureInfo.InvariantCulture, [DateTimeStyles.None,] out t)</c> or <c>TryParseExact</c> with
    /// "HH:mm:ss" / "T", "HH:mm" / "t", or "HH:mm:ss.fffffff" / "O" / "o". Folded: the shape of the format (any of the three
    /// for TryParse) with an hour below 24.
    /// </summary>
    internal static ParseFold FoldTimeOnly(string text, string? exactFormat, out long ticks)
    {
        ticks = 0;
        if (IsBlank(text))
        {
            return ParseFold.Fails;
        }

        if (exactFormat is null or "HH:mm:ss" or "T" && MatchShape(text, "99:99:99", out var a) && TryTime(a, 0, true, 0, out ticks))
        {
            return ParseFold.Parses;
        }

        if (exactFormat is null or "HH:mm" or "t" && MatchShape(text, "99:99", out var b) && TryTime(b, 0, false, 0, out ticks))
        {
            return ParseFold.Parses;
        }

        if (exactFormat is null or "HH:mm:ss.fffffff" or "O" or "o" && MatchShape(text, "99:99:99.9999999", out var c) && TryTime(c, 0, true, 7, out ticks))
        {
            return ParseFold.Parses;
        }

        ticks = 0;
        return ParseFold.Unknown;
    }

    private static bool TryDateTimeShape(string text, string shape, bool hasTime, int fractionDigits, out long ticks)
    {
        ticks = 0;
        if (!MatchShape(text, shape, out var digits) || !TryDate(digits, 0, 4, 6, out var day))
        {
            return false;
        }

        var tod = 0L;
        if (hasTime && !TryTime(digits, 8, true, fractionDigits, out tod))
        {
            return false;
        }

        ticks = day * CalendarArithmetic.TicksPerDay + tod;
        return true;
    }

    /// <summary>
    /// <c>DateTime.TryParse(text, CultureInfo.InvariantCulture, NoCurrentDateDefault | AdjustToUniversal | AssumeUniversal,
    /// out d)</c> (<paramref name="exactFormat"/> null) or <c>DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture,
    /// DateTimeStyles.None, out d)</c>. Folded: a full date (and time) in the format's shape; a text with no offset is read as
    /// it stands by both, so the ticks do not depend on the time zone.
    /// </summary>
    internal static ParseFold FoldDateTime(string text, string? exactFormat, out long ticks)
    {
        ticks = 0;
        if (IsBlank(text))
        {
            return ParseFold.Fails;
        }

        var ok = exactFormat switch
        {
            null => TryDateTimeShape(text, "9999-99-99", false, 0, out ticks) ||
                    TryDateTimeShape(text, "9999-99-99T99:99:99", true, 0, out ticks) ||
                    TryDateTimeShape(text, "9999-99-99 99:99:99", true, 0, out ticks) ||
                    TryDateTimeShape(text, "9999-99-99T99:99:99.9999999", true, 7, out ticks),
            "yyyy-MM-dd" => TryDateTimeShape(text, "9999-99-99", false, 0, out ticks),
            "s" or "yyyy-MM-ddTHH:mm:ss" => TryDateTimeShape(text, "9999-99-99T99:99:99", true, 0, out ticks),
            "yyyy-MM-dd HH:mm:ss" => TryDateTimeShape(text, "9999-99-99 99:99:99", true, 0, out ticks),
            "yyyy-MM-ddTHH:mm:ss.fffffff" => TryDateTimeShape(text, "9999-99-99T99:99:99.9999999", true, 7, out ticks),
            _ => false,
        };
        if (!ok)
        {
            ticks = 0;
        }

        return ok ? ParseFold.Parses : ParseFold.Unknown;
    }

    /// <summary>An offset "+hh:mm" / "-hh:mm" (at most 14:00), or "Z" when <paramref name="allowZ"/>.</summary>
    private static bool TryOffset(string text, bool allowZ, out long offsetTicks)
    {
        offsetTicks = 0;
        if (allowZ && text == "Z")
        {
            return true;
        }

        if (text.Length != 6 || text[0] is not ('+' or '-') || !MatchShape(text.Substring(1), "99:99", out var digits))
        {
            return false;
        }

        var h = Num(digits, 0, 2);
        var m = Num(digits, 2, 2);
        if (m > 59 || h * 60 + m > 14 * 60)
        {
            return false;
        }

        offsetTicks = (text[0] == '-' ? -1 : 1) * (h * CalendarArithmetic.TicksPerHour + m * CalendarArithmetic.TicksPerMinute);
        return true;
    }

    /// <summary>
    /// <c>DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)</c> with "O" /
    /// "o", "yyyy-MM-ddTHH:mm:sszzz", "yyyy-MM-ddTHH:mm:ss.fffffffzzz" or "yyyy-MM-ddTHH:mm:ssK". Folded only when the text
    /// carries its offset ("Z" too for "O", "o" and "K"): without one the runtime takes the local time zone's.
    /// </summary>
    internal static ParseFold FoldDateTimeOffset(string text, string exactFormat, out long utcTicks, out long offsetTicks)
    {
        utcTicks = 0;
        offsetTicks = 0;
        if (IsBlank(text))
        {
            return ParseFold.Fails;
        }

        var (shape, fraction, allowZ) = exactFormat switch
        {
            "O" or "o" => ("9999-99-99T99:99:99.9999999", 7, true),
            "yyyy-MM-ddTHH:mm:sszzz" => ("9999-99-99T99:99:99", 0, false),
            "yyyy-MM-ddTHH:mm:ss.fffffffzzz" => ("9999-99-99T99:99:99.9999999", 7, false),
            "yyyy-MM-ddTHH:mm:ssK" => ("9999-99-99T99:99:99", 0, true),
            _ => (string.Empty, 0, false),
        };
        if (shape.Length == 0 || text.Length <= shape.Length ||
            !TryDateTimeShape(text.Substring(0, shape.Length), shape, true, fraction, out var local) ||
            !TryOffset(text.Substring(shape.Length), allowZ, out var offset))
        {
            return ParseFold.Unknown;
        }

        var utc = local - offset;
        if (utc < CalendarArithmetic.DateTimeMinTicks || utc > CalendarArithmetic.DateTimeMaxTicks)
        {
            return ParseFold.Unknown;
        }

        utcTicks = utc;
        offsetTicks = offset;
        return ParseFold.Parses;
    }

    /// <summary>
    /// <c>TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out t)</c> (<paramref name="exactFormat"/> null) or
    /// <c>TryParseExact</c> with "c" or "g" (no styles). Folded: <c>[-][d.]hh:mm:ss[.f]</c> (days only for TryParse and
    /// "c") with two-digit hours below 24, minutes and seconds below 60, and one to seven fraction digits, inside the
    /// TimeSpan range. ("24:00:00" is 24 days to TryParse and "g".)
    /// </summary>
    internal static ParseFold FoldTimeSpan(string text, string? exactFormat, out long ticks)
    {
        ticks = 0;
        if (IsBlank(text))
        {
            return ParseFold.Fails;
        }

        if (exactFormat is not (null or "c" or "g"))
        {
            return ParseFold.Unknown;
        }

        var i = 0;
        var negative = text.Length > 0 && text[0] == '-';
        if (negative) i++;
        BigInteger days = 0;
        var dot = text.IndexOf('.', i);
        var colon = text.IndexOf(':', i);
        if (dot >= 0 && (colon < 0 || dot < colon))
        {
            var dayText = text.Substring(i, dot - i);
            if (exactFormat == "g" || dayText.Length is 0 or > 8 || !MatchShape(dayText, new string('9', dayText.Length), out _))
            {
                return ParseFold.Unknown;
            }

            days = BigInteger.Parse(dayText, NumberStyles.None, CultureInfo.InvariantCulture);
            i = dot + 1;
        }

        var rest = text.Substring(i);
        long tod;
        if (MatchShape(rest, "99:99:99", out var a))
        {
            if (!TryTime(a, 0, true, 0, out tod)) return ParseFold.Unknown;
        }
        else if (rest.Length is > 9 and <= 16 && rest[8] == '.' && MatchShape(rest, "99:99:99." + new string('9', rest.Length - 9), out var b))
        {
            if (!TryTime(b, 0, true, rest.Length - 9, out tod)) return ParseFold.Unknown;
        }
        else
        {
            return ParseFold.Unknown;
        }

        var total = days * CalendarArithmetic.TicksPerDay + tod;
        if (negative) total = -total;
        if (total < long.MinValue || total > long.MaxValue)
        {
            return ParseFold.Unknown;
        }

        ticks = (long)total;
        return ParseFold.Parses;
    }

    private static (int Year, int Month, int Day) CivilFromDayNumber(long dayNumber)
    {
        // 400-year cycles of 146097 days from 0001-01-01.
        var n = dayNumber;
        var y400 = n / 146097; n -= y400 * 146097;
        var y100 = Math.Min(n / 36524, 3); n -= y100 * 36524;
        var y4 = n / 1461; n -= y4 * 1461;
        var y1 = Math.Min(n / 365, 3); n -= y1 * 365;
        var year = (int)(y400 * 400 + y100 * 100 + y4 * 4 + y1 + 1);
        var month = 1;
        while (month < 12 && CalendarArithmetic.TryComputeDayNumber(year, month + 1, 1, out var next) && next <= dayNumber)
        {
            month++;
        }

        CalendarArithmetic.TryComputeDayNumber(year, month, 1, out var first);
        return (year, month, (int)(dayNumber - first) + 1);
    }

    private static string D2(long v) => v.ToString("00", CultureInfo.InvariantCulture);

    private static string Iso(long dayNumber)
    {
        var (y, m, d) = CivilFromDayNumber(dayNumber);
        return $"{y.ToString("0000", CultureInfo.InvariantCulture)}-{D2(m)}-{D2(d)}";
    }

    private static string Clock(long timeOfDayTicks, bool seconds, bool fraction)
    {
        var text = $"{D2(timeOfDayTicks / CalendarArithmetic.TicksPerHour)}:{D2(timeOfDayTicks / CalendarArithmetic.TicksPerMinute % 60)}";
        if (seconds) text += ":" + D2(timeOfDayTicks / CalendarArithmetic.TicksPerSecond % 60);
        if (fraction) text += "." + (timeOfDayTicks % CalendarArithmetic.TicksPerSecond).ToString("0000000", CultureInfo.InvariantCulture);
        return text;
    }

    /// <summary><c>DateOnly.ToString("O" or "yyyy-MM-dd")</c> when <paramref name="iso"/>, else the invariant "d" (MM/dd/yyyy).</summary>
    internal static string FormatDateOnly(long dayNumber, bool iso)
    {
        if (iso) return Iso(dayNumber);
        var (y, m, d) = CivilFromDayNumber(dayNumber);
        return $"{D2(m)}/{D2(d)}/{y.ToString("0000", CultureInfo.InvariantCulture)}";
    }

    /// <summary><c>TimeOnly.ToString</c> with "O", "HH:mm:ss", or (any other, the invariant "t") "HH:mm".</summary>
    internal static string FormatTimeOnly(long ticks, string? format) => format switch
    {
        "O" => Clock(ticks, true, true),
        "HH:mm:ss" => Clock(ticks, true, false),
        _ => Clock(ticks, false, false),
    };

    /// <summary>The Kind-free formats of <c>DateTime.ToString</c>: "s", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd", "HH:mm:ss"; else null.</summary>
    internal static string? FormatDateTime(long ticks, string format)
    {
        var day = ticks / CalendarArithmetic.TicksPerDay;
        var tod = ticks % CalendarArithmetic.TicksPerDay;
        return format switch
        {
            "s" or "yyyy-MM-ddTHH:mm:ss" => Iso(day) + "T" + Clock(tod, true, false),
            "yyyy-MM-dd HH:mm:ss" => Iso(day) + " " + Clock(tod, true, false),
            "yyyy-MM-dd" => Iso(day),
            "HH:mm:ss" => Clock(tod, true, false),
            _ => null,
        };
    }

    /// <summary><c>DateTimeOffset.ToString</c>: "O" is the local date-time, seven fraction digits and "+hh:mm"; the others as <see cref="FormatDateTime"/> on the local date-time.</summary>
    internal static string? FormatDateTimeOffset(long utcTicks, long offsetTicks, string format)
    {
        var local = utcTicks + offsetTicks;
        if (format != "O")
        {
            return FormatDateTime(local, format);
        }

        var off = Math.Abs(offsetTicks);
        return Iso(local / CalendarArithmetic.TicksPerDay) + "T" + Clock(local % CalendarArithmetic.TicksPerDay, true, true) +
               (offsetTicks < 0 ? "-" : "+") + D2(off / CalendarArithmetic.TicksPerHour) + ":" + D2(off / CalendarArithmetic.TicksPerMinute % 60);
    }

    /// <summary><c>TimeSpan.ToString("c")</c> (<c>[-][d.]hh:mm:ss[.fffffff]</c>) or "g" (<c>[-][d:]h:mm:ss[.FFFFFFF]</c>, invariant); else null.</summary>
    internal static string? FormatTimeSpan(long ticks, string format)
    {
        if (format is not ("c" or "g"))
        {
            return null;
        }

        var magnitude = BigInteger.Abs(ticks);
        var days = magnitude / CalendarArithmetic.TicksPerDay;
        var rest = (long)(magnitude % CalendarArithmetic.TicksPerDay);
        var h = rest / CalendarArithmetic.TicksPerHour;
        var m = rest / CalendarArithmetic.TicksPerMinute % 60;
        var s = rest / CalendarArithmetic.TicksPerSecond % 60;
        var f = rest % CalendarArithmetic.TicksPerSecond;
        var sb = new StringBuilder();
        if (ticks < 0) sb.Append('-');
        if (format == "c")
        {
            if (!days.IsZero) sb.Append(days.ToString(CultureInfo.InvariantCulture)).Append('.');
            sb.Append(D2(h)).Append(':').Append(D2(m)).Append(':').Append(D2(s));
            if (f != 0) sb.Append('.').Append(f.ToString("0000000", CultureInfo.InvariantCulture));
        }
        else
        {
            if (!days.IsZero) sb.Append(days.ToString(CultureInfo.InvariantCulture)).Append(':');
            sb.Append(h.ToString(CultureInfo.InvariantCulture)).Append(':').Append(D2(m)).Append(':').Append(D2(s));
            if (f != 0) sb.Append('.').Append(f.ToString("0000000", CultureInfo.InvariantCulture).TrimEnd('0'));
        }

        return sb.ToString();
    }
}
