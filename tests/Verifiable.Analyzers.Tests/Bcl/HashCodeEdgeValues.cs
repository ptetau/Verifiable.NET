using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// The edge values of each basic value type whose parameterless <c>GetHashCode()</c> the manifest lists as total (#391). No test
/// framework and no global state, so the same file is compiled into a console probe that runs on .NET 8, 9, 10 and 11.
/// </summary>
internal static class HashCodeEdgeValues
{
    public static IReadOnlyList<(string Type, object Value)> All()
    {
        var all = new List<(string, object)>();
        void Add(string type, params object[] values)
        {
            foreach (var value in values)
            {
                all.Add((type, value));
            }
        }

        Add("sbyte", sbyte.MinValue, (sbyte)-1, (sbyte)0, sbyte.MaxValue);
        Add("byte", byte.MinValue, (byte)1, byte.MaxValue);
        Add("short", short.MinValue, (short)-1, (short)0, short.MaxValue);
        Add("ushort", ushort.MinValue, (ushort)1, ushort.MaxValue);
        Add("int", int.MinValue, -1, 0, int.MaxValue);
        Add("uint", uint.MinValue, 1u, uint.MaxValue);
        Add("long", long.MinValue, -1L, 0L, long.MaxValue);
        Add("ulong", ulong.MinValue, 1UL, ulong.MaxValue);
        Add("nint", nint.MinValue, (nint)(-1), (nint)0, nint.MaxValue);
        Add("nuint", nuint.MinValue, (nuint)1, nuint.MaxValue);
        Add("Int128", Int128.MinValue, (Int128)(-1), (Int128)0, Int128.MaxValue);
        Add("UInt128", UInt128.MinValue, (UInt128)1, UInt128.MaxValue);
        Add("float", float.NaN, -float.NaN, BitConverter.Int32BitsToSingle(0x7FC00001), float.PositiveInfinity, float.NegativeInfinity, float.MinValue, float.MaxValue, float.Epsilon, 0f, -0f);
        Add("double", double.NaN, -double.NaN, BitConverter.Int64BitsToDouble(0x7FF8000000000001L), double.PositiveInfinity, double.NegativeInfinity, double.MinValue, double.MaxValue, double.Epsilon, 0d, -0d);
        Add("decimal", decimal.MinValue, decimal.MaxValue, 0m, 1.0m, 1.00m, -0m, decimal.MinusOne, 0.0000000000000000000000000001m);
        Add("Half", Half.NaN, Half.PositiveInfinity, Half.NegativeInfinity, Half.MinValue, Half.MaxValue, Half.Epsilon, Half.Zero, Half.NegativeZero);
        Add("bool", false, true);
        Add("char", char.MinValue, 'a', '\ud800', char.MaxValue);
        Add("DateOnly", DateOnly.MinValue, DateOnly.MaxValue, default(DateOnly));
        Add("TimeOnly", TimeOnly.MinValue, TimeOnly.MaxValue, default(TimeOnly));
        Add("DateTime", DateTime.MinValue, DateTime.MaxValue, default(DateTime), new DateTime(0, DateTimeKind.Utc), new DateTime(DateTime.MaxValue.Ticks, DateTimeKind.Local));
        Add("DateTimeOffset", DateTimeOffset.MinValue, DateTimeOffset.MaxValue, default(DateTimeOffset), DateTimeOffset.UnixEpoch);
        Add("TimeSpan", TimeSpan.MinValue, TimeSpan.MaxValue, TimeSpan.Zero);
        Add("Guid", Guid.Empty, Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff", CultureInfo.InvariantCulture));
        return all;
    }

    /// <summary>The hash of each edge value, called twice. A value whose call threw is reported with the exception type.</summary>
    public static IEnumerable<string> Run()
    {
        foreach (var (type, value) in All())
        {
            string text;
            try
            {
                var first = value.GetHashCode();
                var second = value.GetHashCode();
                text = first == second ? "ok" : "UNSTABLE in one process";
            }
            catch (Exception e)
            {
                text = "THREW " + e.GetType().Name;
            }

            yield return type + ": " + text;
        }
    }
}
