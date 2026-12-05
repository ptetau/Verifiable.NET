using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Verifiable.Analyzers.Smt;
using Xunit;
using static Verifiable.Analyzers.Smt.InvariantText;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The analyzer folds invariant TryParse and ToString on constants with its own code (<see cref="InvariantText"/>), never with
/// the host's parser. These tests compare that code with the runtime the tests run on (.NET 10 and 11 in CI; the same cases
/// were run on .NET 8 to 11 in several time zones): a text it folds must parse (or fail) exactly as the runtime says, and a
/// value it formats must print as the runtime prints it.
/// </summary>
public class InvariantTextTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static void Agree(string what, string text, ParseFold fold, bool ok, bool sameValue, List<string> errors)
    {
        if (fold == ParseFold.Unknown) return;
        if (fold == ParseFold.Fails ? ok : !(ok && sameValue))
        {
            errors.Add($"{what} [{string.Concat(text.Select(c => c < 32 || c > 126 ? $"\\u{(int)c:x4}" : c.ToString()))}]: fold {fold}, runtime {ok}");
        }
    }

    private static string Digits(Random rnd, int n) => string.Concat(Enumerable.Range(0, n).Select(_ => (char)('0' + rnd.Next(10))));

    private static string Pick(Random rnd, string alphabet, int maxLen) =>
        string.Concat(Enumerable.Range(0, rnd.Next(maxLen + 1)).Select(_ => alphabet[rnd.Next(alphabet.Length)]));

    [Fact]
    public void DecimalFold_AgreesWithTheRuntime()
    {
        var rnd = new Random(227);
        var texts = new List<string>
        {
            "123.45", "1,234.50", "1,000", "-0", "-0.00", "1.00", "000.000", "0.0000000000000000000000000001", "1.0000000000000000000000000000",
            "79228162514264337593543950335", "9999999999999999999999999999", "1,23", "1234,567", "1,,0", "1,", "1.", ".5", "1-", " 1 ", "1\0", "\01",
            "", " ", "\0", "not-a-decimal", "1e5", "\u00a01", "\uff11", "12,345,678,901,234,567,890,123,456,789",
        };
        for (var i = 0; i < 3000; i++)
        {
            texts.Add(rnd.Next(3) switch
            {
                0 => Pick(rnd, "0123456789.+- \t\0,e", 12),
                1 => (rnd.Next(2) == 0 ? "-" : "") + rnd.Next(1, 1000) + string.Concat(Enumerable.Range(0, rnd.Next(5)).Select(_ => "," + Digits(rnd, rnd.Next(5) == 0 ? 2 : 3))) + "." + Digits(rnd, rnd.Next(1, 10)),
                _ => (rnd.Next(2) == 0 ? " " : "") + (rnd.Next(2) == 0 ? "-" : "") + Digits(rnd, rnd.Next(31)) + (rnd.Next(2) == 0 ? "." + Digits(rnd, rnd.Next(31)) : ""),
            });
        }

        var errors = new List<string>();
        foreach (var t in texts)
        {
            foreach (var (style, point) in new[] { (NumberStyles.Number, true), (NumberStyles.Integer, false) })
            {
                var fold = FoldDecimal(t, point, out var own);
                var ok = decimal.TryParse(t, style, Inv, out var rt);
                Agree($"decimal {style}", t, fold, ok, decimal.GetBits(rt).SequenceEqual(decimal.GetBits(own)), errors);
            }
        }

        Assert.Empty(errors);
        Assert.Equal(ParseFold.Parses, FoldDecimal("1,234.50", true, out var v));
        Assert.Equal(1234.50m, v);
        Assert.Equal(ParseFold.Unknown, FoldDecimal("1,,0", true, out _));
        Assert.Equal(ParseFold.Fails, FoldDecimal("not-a-decimal", true, out _));
    }

    [Fact]
    public void GuidFold_AgreesWithTheRuntime()
    {
        var rnd = new Random(228);
        var texts = new List<string> { "invalid-guid", "", " ", "{0x0,0x0,0x0,{0x0,0x0,0x0,0x0,0x0,0x0,0x0,0x0}}", "+123abcd-4567-89ef-0123-456789abcdef", "0x23abcd-4567-89ef-0123-456789abcdef" };
        for (var i = 0; i < 3000; i++)
        {
            var bytes = new byte[16];
            rnd.NextBytes(bytes);
            var s = new Guid(bytes).ToString("NDBPX"[rnd.Next(5)].ToString());
            if (rnd.Next(2) == 0) s = s.ToUpperInvariant();
            if (rnd.Next(3) == 0)
            {
                var sb = new StringBuilder(s);
                sb[rnd.Next(sb.Length)] = "0aF+-{}() ,gx\0"[rnd.Next(14)];
                s = sb.ToString();
            }

            texts.Add(s);
        }

        var errors = new List<string>();
        foreach (var t in texts)
        {
            static BigInteger Big(Guid g) => BigInteger.Parse("0" + g.ToString("N"), NumberStyles.AllowHexSpecifier, Inv);
            var fold = FoldGuid(t, null, out var own);
            Agree("Guid.TryParse", t, fold, Guid.TryParse(t, out var rt), Big(rt) == own, errors);
            foreach (var f in new[] { "N", "D", "B", "P", "X" })
            {
                fold = FoldGuid(t, f, out own);
                Agree($"Guid.TryParseExact {f}", t, fold, Guid.TryParseExact(t, f, out rt), Big(rt) == own, errors);
            }
        }

        Assert.Empty(errors);
    }

    [Fact]
    public void CalendarFolds_AgreeWithTheRuntime_AndLeaveOutHour24AndMissingOffsets()
    {
        var rnd = new Random(229);
        string Two(int max) => rnd.Next(max).ToString("00", Inv);
        string Date() => rnd.Next(4) == 0 ? $"{Two(14)}/{Two(33)}/{rnd.Next(10000):0000}" : $"{(rnd.Next(5) == 0 ? rnd.Next(10000) : rnd.Next(1990, 2031)):0000}-{Two(14)}-{Two(33)}";
        string Time(bool sec, int frac) => $"{Two(26)}:{Two(61)}" + (sec ? ":" + Two(61) : "") + (frac > 0 ? "." + Digits(rnd, frac) : "");
        string Offset() => rnd.Next(5) switch { 0 => "Z", 1 => "", _ => (rnd.Next(2) == 0 ? "+" : "-") + Two(16) + ":" + (rnd.Next(2) == 0 ? "00" : Two(61)) };
        var texts = new List<string> { "2024-02-29", "2023-02-29", "0001-01-01", "9999-12-31", "0000-01-01", "24:00", "24:00:00", "2024-01-05T24:00:00", "9999-12-31T23:59:59-01:00", "0001-01-01T00:00:00.0000000+14:00", "Feb 29", "02/29", "", " ", "\0" };
        for (var i = 0; i < 2000; i++)
        {
            texts.Add(rnd.Next(6) switch
            {
                0 => Date(),
                1 => Time(rnd.Next(2) == 0, rnd.Next(3) == 0 ? 7 : 0),
                2 => Date() + (rnd.Next(2) == 0 ? "T" : " ") + Time(true, rnd.Next(3) == 0 ? 7 : 0),
                3 => Date() + "T" + Time(true, rnd.Next(2) == 0 ? 7 : 0) + Offset(),
                _ => Pick(rnd, "0123456789-:/T .Z+", 22),
            });
        }

        var errors = new List<string>();
        var universal = DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal;
        foreach (var t in texts)
        {
            var fold = FoldDateOnly(t, null, out var day);
            Agree("DateOnly.TryParse", t, fold, DateOnly.TryParse(t, Inv, out var d), d.DayNumber == day, errors);
            foreach (var f in new[] { "O", "o", "yyyy-MM-dd", "MM/dd/yyyy", "d" })
            {
                fold = FoldDateOnly(t, f, out day);
                Agree($"DateOnly.TryParseExact {f}", t, fold, DateOnly.TryParseExact(t, f, Inv, DateTimeStyles.None, out d), d.DayNumber == day, errors);
            }

            fold = FoldTimeOnly(t, null, out var ticks);
            Agree("TimeOnly.TryParse", t, fold, TimeOnly.TryParse(t, Inv, out var to), to.Ticks == ticks, errors);
            foreach (var f in new[] { "O", "o", "HH:mm:ss", "HH:mm", "HH:mm:ss.fffffff", "T", "t" })
            {
                fold = FoldTimeOnly(t, f, out ticks);
                Agree($"TimeOnly.TryParseExact {f}", t, fold, TimeOnly.TryParseExact(t, f, Inv, DateTimeStyles.None, out to), to.Ticks == ticks, errors);
            }

            fold = FoldDateTime(t, null, out ticks);
            Agree("DateTime.TryParse", t, fold, DateTime.TryParse(t, Inv, universal, out var dt), dt.Ticks == ticks, errors);
            foreach (var f in new[] { "yyyy-MM-dd", "s", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fffffff" })
            {
                fold = FoldDateTime(t, f, out ticks);
                Agree($"DateTime.TryParseExact {f}", t, fold, DateTime.TryParseExact(t, f, Inv, DateTimeStyles.None, out dt), dt.Ticks == ticks, errors);
            }

            foreach (var f in new[] { "O", "o", "yyyy-MM-ddTHH:mm:sszzz", "yyyy-MM-ddTHH:mm:ss.fffffffzzz", "yyyy-MM-ddTHH:mm:ssK" })
            {
                fold = FoldDateTimeOffset(t, f, out var utc, out var off);
                Agree($"DateTimeOffset.TryParseExact {f}", t, fold, DateTimeOffset.TryParseExact(t, f, Inv, DateTimeStyles.None, out var dto), dto.UtcTicks == utc && dto.Offset.Ticks == off, errors);
            }
        }

        Assert.Empty(errors);

        // Runtime-dependent texts are never folded.
        Assert.Equal(ParseFold.Unknown, FoldTimeOnly("24:00", null, out _));
        Assert.Equal(ParseFold.Unknown, FoldDateTime("2024-01-05T24:00:00", "s", out _));
        Assert.Equal(ParseFold.Unknown, FoldDateOnly("02/29", null, out _));
        Assert.Equal(ParseFold.Unknown, FoldDateTimeOffset("2024-01-05T09:05:03.0000000", "O", out _, out _));
        Assert.Equal(ParseFold.Unknown, FoldDateTimeOffset("2024-01-05T09:05:03", "yyyy-MM-ddTHH:mm:ssK", out _, out _));
    }

    [Fact]
    public void TimeSpanFold_AgreesWithTheRuntime()
    {
        var rnd = new Random(230);
        var texts = new List<string> { "1.02:03:04", "10675199.02:48:05.4775807", "10675199.02:48:05.4775808", "-10675199.02:48:05.4775808", "-00:00:00", "24:00:00", "1:2:3", "", " ", "\0" };
        for (var i = 0; i < 3000; i++)
        {
            var s = (rnd.Next(3) == 0 ? "-" : "") + (rnd.Next(2) == 0 ? rnd.Next(0, 30) + (rnd.Next(5) == 0 ? ":" : ".") : "") +
                    $"{rnd.Next(26):00}:{rnd.Next(61):00}" + (rnd.Next(5) != 0 ? $":{rnd.Next(61):00}" : "") + (rnd.Next(3) == 0 ? "." + Digits(rnd, rnd.Next(1, 9)) : "");
            texts.Add(rnd.Next(6) == 0 ? Pick(rnd, "0123456789-:.", 14) : s);
        }

        var errors = new List<string>();
        foreach (var t in texts)
        {
            var fold = FoldTimeSpan(t, null, out var ticks);
            Agree("TimeSpan.TryParse", t, fold, TimeSpan.TryParse(t, Inv, out var ts), ts.Ticks == ticks, errors);
            foreach (var f in new[] { "c", "g", "G" })
            {
                fold = FoldTimeSpan(t, f, out ticks);
                Agree($"TimeSpan.TryParseExact {f}", t, fold, TimeSpan.TryParseExact(t, f, Inv, out ts), ts.Ticks == ticks, errors);
            }
        }

        Assert.Empty(errors);
    }

    [Fact]
    public void Formatting_AgreesWithTheRuntime()
    {
        var rnd = new Random(231);
        var errors = new List<string>();
        void Same(string what, string? own, string rt)
        {
            if (own != rt) errors.Add($"{what}: own [{own}] runtime [{rt}]");
        }

        var decimals = new List<decimal> { 0m, decimal.Parse("-0.00", Inv), 0.125m, -0.125m, 0.005m, -0.005m, -0.001m, 2.5m, decimal.MaxValue, decimal.MinValue, 0.0000000000000000000000000001m, 1.0000000000000000000000000000m };
        for (var i = 0; i < 3000; i++)
        {
            decimals.Add(new decimal(rnd.Next(), rnd.Next(3) == 0 ? rnd.Next() : 0, rnd.Next(3) == 0 ? rnd.Next() : 0, rnd.Next(2) == 0, (byte)rnd.Next(29)));
        }

        foreach (var d in decimals)
        {
            for (var k = 0; k <= 8; k++) Same($"{d} F{k}", FormatDecimalFixed(d, k), d.ToString("F" + k, Inv));
            Same($"{d} G", FormatDecimalGeneral(d), d.ToString(Inv));
        }

        for (var i = 0; i < 1000; i++)
        {
            var bytes = new byte[16];
            rnd.NextBytes(bytes);
            var g = new Guid(bytes);
            var big = BigInteger.Parse("0" + g.ToString("N"), NumberStyles.AllowHexSpecifier, Inv);
            foreach (var f in "DNBP") Same($"{g} {f}", FormatGuid(big, f), g.ToString(f.ToString()));

            var day = i < 2 ? new[] { 0, 3652058 }[i] : rnd.Next(3652059);
            var date = DateOnly.FromDayNumber(day);
            Same($"DateOnly {day} O", FormatDateOnly(day, true), date.ToString("O", Inv));
            Same($"DateOnly {day} inv", FormatDateOnly(day, false), date.ToString(Inv));

            var tod = i < 2 ? new[] { 0L, 863_999_999_999L }[i] : (long)(rnd.NextDouble() * 864_000_000_000L);
            var time = new TimeOnly(tod);
            Same($"TimeOnly {tod} O", FormatTimeOnly(tod, "O"), time.ToString("O", Inv));
            Same($"TimeOnly {tod} HH:mm:ss", FormatTimeOnly(tod, "HH:mm:ss"), time.ToString("HH:mm:ss", Inv));
            Same($"TimeOnly {tod} inv", FormatTimeOnly(tod, null), time.ToString(Inv));

            var ticks = i < 2 ? new[] { 0L, DateTime.MaxValue.Ticks }[i] : (long)(rnd.NextDouble() * DateTime.MaxValue.Ticks);
            foreach (var f in new[] { "s", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd", "HH:mm:ss" })
            {
                foreach (var kind in new[] { DateTimeKind.Unspecified, DateTimeKind.Utc, DateTimeKind.Local })
                {
                    Same($"DateTime {ticks} {kind} {f}", FormatDateTime(ticks, f), new DateTime(ticks, kind).ToString(f, Inv));
                }
            }

            var off = rnd.Next(-840, 841) * 600_000_000L;
            var lo = Math.Max(0, -off);
            var hi = Math.Min(DateTime.MaxValue.Ticks, DateTime.MaxValue.Ticks - off);
            var utc = lo + (long)(rnd.NextDouble() * (hi - lo));
            var dto = new DateTimeOffset(utc + off, new TimeSpan(off));
            foreach (var f in new[] { "O", "s", "yyyy-MM-dd", "HH:mm:ss", "yyyy-MM-ddTHH:mm:ss" })
            {
                Same($"DateTimeOffset {utc}/{off} {f}", FormatDateTimeOffset(utc, off, f), dto.ToString(f, Inv));
            }

            var span = rnd.Next(4) switch
            {
                0 => rnd.NextInt64(long.MinValue, long.MaxValue),
                1 => rnd.NextInt64(-1_000_000_000_000L, 1_000_000_000_000L),
                2 => new[] { 0L, 1L, -1L, long.MaxValue, long.MinValue }[rnd.Next(5)],
                _ => rnd.NextInt64(-100, 100) * 10_000_000L,
            };
            Same($"TimeSpan {span} c", FormatTimeSpan(span, "c"), new TimeSpan(span).ToString("c", Inv));
            Same($"TimeSpan {span} default", FormatTimeSpan(span, "c"), new TimeSpan(span).ToString());
            Same($"TimeSpan {span} g", FormatTimeSpan(span, "g"), new TimeSpan(span).ToString("g", Inv));
        }

        Assert.Empty(errors);
    }
}
