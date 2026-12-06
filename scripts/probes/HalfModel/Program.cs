// Checks the System.Half model of #194 against the runtime it runs on. Every line it prints that starts with
// "VIOLATION" is a case where the model would be unsound; "NOTE" lines record behaviour the model leaves open.
// Usage: HalfModel [quick]   (quick: a sample of the operand pairs instead of all 2^32 of them)
//
// The reference is exact: a binary16 value is decoded by hand, and a real is rounded to binary16 (to nearest, ties
// to even, overflowing to infinity at 65520) by integer arithmetic on the bits of an exact double. The sum,
// difference and product of two Half values are exact in double, so for them the reference is a single rounding of
// the exact result. The quotient in double is itself rounded; rounding it again to binary16 is still correct
// (53 >= 2 * 11 + 2), and a sample of the quotients is checked with exact rationals too.
using System.Numerics;

var quick = args.Contains("quick");
var extraOnly = args.Contains("extra"); // only the checks added last: CompareTo on all pairs, and Half to decimal
var violations = 0L;
var counts = new Dictionary<string, long>();
var gate = new object();
void Count(string what, long n = 1) { lock (gate) counts[what] = counts.TryGetValue(what, out var c) ? c + n : n; }
void Violation(string what)
{
    lock (gate)
    {
        if (violations++ < 40) Console.WriteLine("VIOLATION " + what);
    }
}
var notes = new SortedSet<string>();
void Note(string what) { lock (gate) notes.Add(what); }

Console.WriteLine($"Runtime {Environment.Version}{(quick ? ", quick" : "")}");

var all = Enumerable.Range(0, 65536).Select(i => (ushort)i).ToArray();

// ---- the 128-bit and native integers (wide mode, and the full run) ----------------------------------------------
if (!extraOnly)
{
    CheckWideAndNative();
    if (args.Contains("wide"))
    {
        foreach (var (k, v) in counts.OrderBy(p => p.Key, StringComparer.Ordinal)) Console.WriteLine($"{k}: {v}");
        foreach (var n in notes.Take(40)) Console.WriteLine("NOTE " + n);
        Console.WriteLine(violations == 0 ? "OK: no violation" : $"{violations} violations");
        return violations == 0 ? 0 : 1;
    }
}

// ---- CompareTo: -1, 0 or 1; NaN below everything and equal to itself; -0 equals +0 ---------------------------------
Parallel.For(0, 65536, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
{
    var a = BitConverter.UInt16BitsToHalf((ushort)i);
    var x = Decode((ushort)i);
    for (var j = 0; j < 65536; j++)
    {
        var y = Decode((ushort)j);
        var expected = x < y ? -1 : x > y ? 1 : x == y ? 0 : double.IsNaN(x) ? (double.IsNaN(y) ? 0 : -1) : 1;
        if (a.CompareTo(BitConverter.UInt16BitsToHalf((ushort)j)) != expected) Violation($"CompareTo {i:X4} {j:X4}");
    }
});
Count("CompareTo pairs checked", 65536L * 65536);

// ---- Half to decimal: the facts the model of float to decimal states (Half to float is exact) ----------------------
foreach (var bits in all)
{
    var x = Decode(bits);
    if (!double.IsFinite(x)) continue;
    var m = (decimal)BitConverter.UInt16BitsToHalf(bits);
    var (xn, xd) = Rational(x);
    var (mn, md) = DecimalRational(m);
    // |m - x| <= 1e-6 * |x| + 0.5e-28, as exact rationals: |mn/md - xn/xd| * 2e28 * xd * md <= (2e22 * |xn| + xd) * md
    var lhs = BigInteger.Abs(mn * xd - xn * md) * BigInteger.Pow(10, 28) * 2;
    var rhs = (BigInteger.Pow(10, 22) * 2 * BigInteger.Abs(xn) + xd) * md;
    if (lhs > rhs) Violation($"(decimal)Half {bits:X4} = {m} is not within 1e-6 * |x| + 0.5e-28 of {x:R}");
    if ((x > 0 && m < 0) || (x < 0 && m > 0) || (x == 0 && m != 0)) Violation($"(decimal)Half {bits:X4} = {m}: the sign");
}
Count("Half to decimal bound checked", 65536);
if (extraOnly)
{
    foreach (var (k, v) in counts.OrderBy(p => p.Key, StringComparer.Ordinal)) Console.WriteLine($"{k}: {v}");
    Console.WriteLine(violations == 0 ? "OK: no violation" : $"{violations} violations");
    return violations == 0 ? 0 : 1;
}

// ---- decoding: Half to double and float is exact -------------------------------------------------------------
foreach (var bits in all)
{
    var h = BitConverter.UInt16BitsToHalf(bits);
    var exact = Decode(bits);
    if (!SameDouble((double)h, exact)) Violation($"(double)Half {bits:X4}: {(double)h} != {exact}");
    if (!SameDouble((double)(float)h, exact)) Violation($"(float)Half {bits:X4}: {(float)h} != {exact}");
}
Count("decode checked", 65536);

// ---- unary operators, increment, decrement --------------------------------------------------------------------
foreach (var bits in all)
{
    var h = BitConverter.UInt16BitsToHalf(bits);
    var x = Decode(bits);
    var neg = -h;
    if (double.IsNaN(x) ? !Half.IsNaN(neg) : !SameDouble(Decode(BitConverter.HalfToUInt16Bits(neg)), -x)) Violation($"-{bits:X4}");
    var plus = +h;
    if (BitConverter.HalfToUInt16Bits(plus) != bits) Violation($"+{bits:X4}");
    var inc = h; inc++;
    CheckResult($"{bits:X4}++", inc, RoundToHalf(x + 1.0));
    var dec = h; dec--;
    CheckResult($"{bits:X4}--", dec, RoundToHalf(x - 1.0));
}
Count("unary checked", 65536);

// ---- binary operators ------------------------------------------------------------------------------------------
var rng = new Random(194);
var outer = quick ? Enumerable.Range(0, 600).Select(_ => (ushort)rng.Next(65536)).Concat(Specials()).Distinct().ToArray() : all;
Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, outer.Length, 64), new ParallelOptions { MaxDegreeOfParallelism = 2 }, range =>
{
    long pairs = 0;
    for (var i = range.Item1; i < range.Item2; i++)
    {
        var abits = outer[i];
        var a = BitConverter.UInt16BitsToHalf(abits);
        var x = Decode(abits);
        var fa = (float)x;
        for (var j = 0; j < 65536; j++)
        {
            var bbits = (ushort)j;
            var b = BitConverter.UInt16BitsToHalf(bbits);
            var y = Decode(bbits);
            pairs++;
            CheckResult2("+", abits, bbits, a + b, RoundToHalf(x + y));
            CheckResult2("-", abits, bbits, a - b, RoundToHalf(x - y));
            CheckResult2("*", abits, bbits, a * b, RoundToHalf(x * y));
            CheckResult2("/", abits, bbits, a / b, RoundToHalf(x / y));
            // % is fmod: exact, so the double fmod of the exact values is the reference, and it is a Half value.
            var rem = a % b;
            var refRem = x % y;
            if (!double.IsNaN(refRem) && !SameDouble(RoundToHalf(refRem), refRem)) Violation($"fmod not exact in binary16: {abits:X4} % {bbits:X4}");
            CheckResult2("%", abits, bbits, rem, refRem);
            CheckRemainderFacts(abits, bbits, x, y, Decode(BitConverter.HalfToUInt16Bits(rem)));

            // Comparisons are IEEE: those of the exact values (NaN compares false, -0 == +0); Equals says NaN equals NaN.
            var fb = (float)y;
            if ((a == b) != (fa == fb) || (a != b) != (fa != fb) || (a < b) != (fa < fb) || (a <= b) != (fa <= fb) ||
                (a > b) != (fa > fb) || (a >= b) != (fa >= fb))
                Violation($"comparison {abits:X4} {bbits:X4}");
            if (a.Equals(b) != (x == y || (double.IsNaN(x) && double.IsNaN(y)))) Violation($"Equals {abits:X4} {bbits:X4}");
        }
    }
    Count("binary pairs checked", pairs);
});

// A sample of the quotients against exact rationals (the double reference above relies on double rounding).
for (var k = 0; k < (quick ? 20_000 : 2_000_000); k++)
{
    var abits = (ushort)rng.Next(65536);
    var bbits = (ushort)rng.Next(65536);
    var x = Decode(abits);
    var y = Decode(bbits);
    if (!double.IsFinite(x) || !double.IsFinite(y) || y == 0 || x == 0) continue;
    var q = BitConverter.UInt16BitsToHalf(abits) / BitConverter.UInt16BitsToHalf(bbits);
    var (n1, d1) = Rational(x);
    var (n2, d2) = Rational(y);
    var expected = RoundRationalToHalf(n1 * d2, d1 * n2);
    if (!SameDouble(Decode(BitConverter.HalfToUInt16Bits(q)), expected)) Violation($"exact quotient {abits:X4} / {bbits:X4}");
    Count("exact quotients checked");
}

// ---- conversions to Half -----------------------------------------------------------------------------------------
// float: every bit pattern (a sample when quick).
Parallel.For(0, 256, new ParallelOptions { MaxDegreeOfParallelism = 2 }, hi =>
{
    long n = 0;
    var step = quick ? 4093u : 1u;
    for (var lo = 0u; lo < (1u << 24); lo += step)
    {
        var fbits = ((uint)hi << 24) | lo;
        var f = BitConverter.UInt32BitsToSingle(fbits);
        n++;
        CheckResultQuiet($"(Half)float {fbits:X8}", (Half)f, RoundToHalf(f));
    }
    Count("float to Half checked", n);
});

// double: random doubles, and the values next to every tie and to the overflow threshold, where rounding through
// float first would give another answer.
var doubleSamples = new List<double>();
for (var k = 0; k < (quick ? 200_000 : 20_000_000); k++)
{
    doubleSamples.Add(BitConverter.Int64BitsToDouble(rng.NextInt64()));
    doubleSamples.Add((rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-30, 18)));
}
foreach (var bits in all)
{
    var x = Decode(bits);
    if (!double.IsFinite(x)) continue;
    var next = Decode((ushort)(bits + 1));
    if (!double.IsFinite(next)) next = x >= 0 ? 65536 : -65536;
    var tie = (x + next) / 2;
    foreach (var d in new[] { tie, Math.BitIncrement(tie), Math.BitDecrement(tie), tie + Math.Abs(tie) * 1e-12, tie - Math.Abs(tie) * 1e-12, tie + 1e-30, tie - 1e-30 })
        doubleSamples.Add(d);
}
doubleSamples.AddRange(new[] { 65504.0, 65519.0, 65519.99999, Math.BitDecrement(65520.0), 65520.0, 65536.0, 1e300, double.MaxValue, double.Epsilon, 2.98023223876953125E-8, Math.BitIncrement(2.98023223876953125E-8), double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0.0 });
var doubleViaFloatDiffers = 0;
foreach (var d in doubleSamples)
{
    CheckResultQuiet($"(Half)double {BitConverter.DoubleToInt64Bits(d):X16} ({d:R})", (Half)d, RoundToHalf(d));
    if (BitConverter.HalfToUInt16Bits((Half)d) != BitConverter.HalfToUInt16Bits((Half)(float)d) && !double.IsNaN(d)) doubleViaFloatDiffers++;
}
Count("double to Half checked", doubleSamples.Count);
Count("double to Half differs from (Half)(float)double (expected > 0: the runtime rounds once)", doubleViaFloatDiffers);

// The integers: all of short, ushort, char, byte, sbyte; int, uint, long and ulong near the overflow threshold and at random.
for (var v = (int)short.MinValue; v <= ushort.MaxValue; v++)
{
    if (v >= short.MinValue && v <= short.MaxValue) CheckResultQuiet($"(Half)(short){v}", (Half)(short)v, RoundToHalf(v));
    if (v >= 0) { CheckResultQuiet($"(Half)(ushort){v}", (Half)(ushort)v, RoundToHalf(v)); CheckResultQuiet($"(Half)(char){v}", (Half)(char)v, RoundToHalf(v)); }
    if (v >= 0 && v <= 255) CheckResultQuiet($"(Half)(byte){v}", (Half)(byte)v, RoundToHalf(v));
    if (v >= -128 && v <= 127) CheckResultQuiet($"(Half)(sbyte){v}", (Half)(sbyte)v, RoundToHalf(v));
}
var ints = new List<long>();
for (long v = -140_000; v <= 140_000; v++) ints.Add(v);
for (var k = 0; k < 2_000_000; k++) ints.Add(rng.NextInt64(long.MinValue, long.MaxValue));
ints.AddRange(new[] { long.MinValue, long.MaxValue, int.MinValue, int.MaxValue, (long)uint.MaxValue, 1L << 24, (1L << 24) + 1, (1L << 53) + 1 });
foreach (var v in ints)
{
    var exact = (double)v; // |v| > 2^53 rounds here, but every such value is far beyond 65520: infinity either way.
    if (v >= int.MinValue && v <= int.MaxValue) CheckResultQuiet($"(Half)(int){v}", (Half)(int)v, RoundToHalf(exact));
    if (v >= 0 && v <= uint.MaxValue) CheckResultQuiet($"(Half)(uint){v}", (Half)(uint)v, RoundToHalf(exact));
    CheckResultQuiet($"(Half)(long){v}", (Half)v, RoundToHalf(exact));
    if (v >= 0) CheckResultQuiet($"(Half)(ulong){v}", (Half)(ulong)v, RoundToHalf(exact));
}
CheckResultQuiet("(Half)ulong.MaxValue", (Half)ulong.MaxValue, double.PositiveInfinity);
Count("integer to Half checked", ints.Count);

// decimal: the runtime converts it to double first, and rounds that to Half once.
var decimalSamples = new List<decimal> { decimal.MaxValue, decimal.MinValue, 0m, -0m, 65504m, 65519.999m, 65520m, 65519.9999999999999999999999m, 0.0000000298023223876953125m, 0.00000002980232238769531250001m, 1m / 3m, 1e-28m, -1e-28m };
for (var k = 0; k < 2_000_000; k++)
{
    var scale = (byte)rng.Next(29);
    decimalSamples.Add(new decimal(rng.Next(), rng.Next(), rng.Next() % 2 == 0 ? 0 : rng.Next(1000), rng.Next(2) == 0, scale));
    decimalSamples.Add((decimal)((rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-30, 18))));
}
foreach (var bits in all)
{
    var x = Decode(bits);
    if (!double.IsFinite(x)) continue;
    var next = Decode((ushort)(bits + 1));
    if (!double.IsFinite(next)) continue;
    var tie = ((decimal)x + (decimal)next) / 2; // exact: both have few digits
    decimalSamples.Add(tie);
    decimalSamples.Add(tie + 1e-26m * Math.Sign(tie));
    decimalSamples.Add(tie - 1e-26m * Math.Sign(tie));
}
var decimalNotCorrect = 0;
foreach (var m in decimalSamples)
{
    var h = (Half)m;
    // The runtimes differ: .NET 8 converts to float first ((Half)(float)m), .NET 11 rounds the decimal itself. The model:
    // the result is not NaN, has the sign of m (a zero for zero), and lies between the roundings of m - e and m + e,
    // e = |m| / 2^22 (the bound the model already states for decimal to float). Rounding is monotone, so this covers
    // the correct rounding of m and the rounding of any float within e of m.
    var (num, den) = DecimalRational(m);
    var e = BigInteger.Abs(num);
    var eden = den << 22;
    var lo = RoundRationalToHalf(num * (eden / den) - e, eden);
    var hi = RoundRationalToHalf(num * (eden / den) + e, eden);
    var r = Decode(BitConverter.HalfToUInt16Bits(h));
    if (double.IsNaN(r) || !(lo <= r && r <= hi) || (m > 0 && double.IsNegative(r)) || (m < 0 && !double.IsNegative(r)) || (m == 0 && r != 0))
        Violation($"(Half)decimal {m}: {r:R} not within [{lo:R}, {hi:R}]");
    if (BitConverter.HalfToUInt16Bits(h) != BitConverter.HalfToUInt16Bits((Half)(double)m)) Count("decimal to Half differs from (Half)(double)m (informative)");
    if (BitConverter.HalfToUInt16Bits(h) != BitConverter.HalfToUInt16Bits((Half)(float)m)) Count("decimal to Half differs from (Half)(float)m (informative)");
    if (r != RoundRationalToHalf(num, den)) decimalNotCorrect++;
    // The bound of decimal to float the model states (and relies on here): within |m| / 2^22.
    var (fn, fd) = Rational((double)(float)m);
    if (BigInteger.Abs(fn * den - num * fd) * (BigInteger.One << 22) > BigInteger.Abs(num) * fd) Violation($"(float)decimal {m} is not within |m| / 2^22");
}
Count("decimal to Half checked", decimalSamples.Count);
Count("decimal to Half not the correct rounding of the decimal (informative)", decimalNotCorrect);

// ---- conversions from Half -----------------------------------------------------------------------------------
foreach (var bits in all)
{
    var h = BitConverter.UInt16BitsToHalf(bits);
    var x = Decode(bits);
    // decimal: NaN and the infinities throw OverflowException; otherwise the same as (decimal)(float)h.
    decimal? m;
    try { m = (decimal)h; } catch (OverflowException) { m = null; }
    if (double.IsFinite(x))
    {
        if (m is null) Violation($"(decimal)Half {bits:X4} threw");
        else if (m != (decimal)(float)h) Violation($"(decimal)Half {bits:X4} = {m}, (decimal)(float) = {(decimal)(float)h}");
    }
    else if (m is not null) Violation($"(decimal)Half {bits:X4} ({x}) did not throw");

    CheckIntegral("byte", x, byte.MinValue, byte.MaxValue, () => (byte)h, () => checked((byte)h));
    CheckIntegral("sbyte", x, sbyte.MinValue, sbyte.MaxValue, () => (sbyte)h, () => checked((sbyte)h));
    CheckIntegral("short", x, short.MinValue, short.MaxValue, () => (short)h, () => checked((short)h));
    CheckIntegral("ushort", x, ushort.MinValue, ushort.MaxValue, () => (ushort)h, () => checked((ushort)h));
    CheckIntegral("char", x, char.MinValue, char.MaxValue, () => (char)h, () => checked((char)h));
    CheckIntegral("int", x, int.MinValue, int.MaxValue, () => (int)h, () => checked((int)h));
    CheckIntegral("uint", x, uint.MinValue, uint.MaxValue, () => (uint)h, () => checked((uint)h));
    CheckIntegral("long", x, long.MinValue, long.MaxValue, () => (long)h, () => checked((long)h));
    CheckIntegral("ulong", x, ulong.MinValue, ulong.MaxValue, () => (ulong)h, () => checked((ulong)h));
}
Count("Half to integers checked", 65536);

foreach (var (k, v) in counts.OrderBy(p => p.Key, StringComparer.Ordinal)) Console.WriteLine($"{k}: {v}");
foreach (var n in notes.Take(60)) Console.WriteLine("NOTE " + n);
if (notes.Count > 60) Console.WriteLine($"NOTE ... {notes.Count - 60} more");
Console.WriteLine(violations == 0 ? "OK: no violation" : $"{violations} violations");
return violations == 0 ? 0 : 1;

// ---- checks ------------------------------------------------------------------------------------------------------

void CheckResult(string what, Half actual, double expected)
{
    if (!SameDouble(Decode(BitConverter.HalfToUInt16Bits(actual)), expected)) Violation($"{what}: {(double)actual:R} != {expected:R}");
}

void CheckResultQuiet(string what, Half actual, double expected)
{
    if (!SameDouble(Decode(BitConverter.HalfToUInt16Bits(actual)), expected)) Violation($"{what}: {(double)actual:R} != {expected:R}");
}

void CheckResult2(string op, ushort a, ushort b, Half actual, double expected)
{
    if (!SameDouble(Decode(BitConverter.HalfToUInt16Bits(actual)), expected))
        Violation($"{a:X4} {op} {b:X4}: {(double)actual:R} != {expected:R}");
}

// The facts the model states of fmod (see CfgSsaLowerer.FloatRemainder).
void CheckRemainderFacts(ushort a, ushort b, double l, double r, double rem)
{
    var nan = double.IsNaN(l) || double.IsInfinity(l) || double.IsNaN(r) || r == 0;
    bool ok;
    if (nan) ok = double.IsNaN(rem);
    else if (double.IsInfinity(r)) ok = SameDouble(rem, l);
    else ok = Math.Abs(rem) < Math.Abs(r) && Math.Abs(rem) <= Math.Abs(l) && double.IsNegative(rem) == double.IsNegative(l) && !double.IsNaN(rem);
    if (!ok) Violation($"fmod facts {a:X4} % {b:X4}: {rem:R}");
}

// Unchecked: the truncation when it is in range (the model says nothing of the rest). Checked: throws exactly when
// the truncation is out of range or the value is NaN, and is the truncation otherwise.
void CheckIntegral(string type, double x, BigInteger min, BigInteger max, Func<object> plain, Func<object> chk)
{
    var inRange = !double.IsNaN(x) && !double.IsInfinity(x) && new BigInteger(Math.Truncate(x)) >= min && new BigInteger(Math.Truncate(x)) <= max;
    var expected = inRange ? new BigInteger(Math.Truncate(x)) : BigInteger.Zero;
    var u = ToBig(plain());
    if (inRange && u != expected) Violation($"({type}){x:R} = {u}, expected {expected}");
    if (!inRange) Note($"unchecked ({type}){(double.IsNaN(x) ? "NaN" : x.ToString("R"))} = {u}");
    BigInteger? c;
    try { c = ToBig(chk()); } catch (OverflowException) { c = null; }
    if (inRange && c != expected) Violation($"checked(({type}){x:R}) = {c?.ToString() ?? "throws"}, expected {expected}");
    if (!inRange && c is not null) Violation($"checked(({type}){x:R}) = {c}, expected OverflowException");
}

static BigInteger ToBig(object o) => o switch
{
    byte v => v,
    sbyte v => v,
    short v => v,
    ushort v => v,
    char v => v,
    int v => v,
    uint v => v,
    long v => v,
    ulong v => v,
    _ => throw new InvalidOperationException(),
};

// Int128, UInt128, nint and nuint (64-bit process here; nint is then long, nuint ulong):
// - to Half: rounded once to nearest-even, infinity at 65520 (whatever the route through double, as every value
//   that rounds differently there is far beyond 65520);
// - Half to Int128 and UInt128 is (Int128)(double)h, checked and unchecked, throws included (so the model of double
//   to Int128 applies); Half to nint and nuint truncates as Half to long and ulong do, and the checked forms throw
//   exactly when the truncation is out of range (NaN and the infinities too).
void CheckWideAndNative()
{
    var wideRng = new Random(1940);
    var values = new List<BigInteger>();
    for (var v = -140_000; v <= 140_000; v++) values.Add(v);
    for (var k = 0; k < 2_000_000; k++)
    {
        var bits = wideRng.Next(1, 128);
        var mag = (new BigInteger(wideRng.NextInt64()) << 64 | new BigInteger((ulong)wideRng.NextInt64())) & ((BigInteger.One << bits) - 1);
        values.Add(wideRng.Next(2) == 0 ? mag : -mag);
    }
    foreach (var e in new[] { 53, 54, 63, 64, 65, 88, 100, 104, 126, 127 })
    {
        values.Add(BigInteger.One << e); values.Add((BigInteger.One << e) - 1); values.Add((BigInteger.One << e) + 1); values.Add(-(BigInteger.One << e));
    }
    values.Add((BigInteger.One << 128) - 1);
    var i128Min = -(BigInteger.One << 127);
    var i128Max = (BigInteger.One << 127) - 1;
    var u128Max = (BigInteger.One << 128) - 1;
    long n = 0;
    foreach (var v in values)
    {
        var expected = v.IsZero ? 0.0 : RoundRationalToHalf(v, BigInteger.One);
        if (v >= i128Min && v <= i128Max) { n++; CheckResultQuiet($"(Half)(Int128){v}", (Half)(Int128)v, expected); }
        if (v >= 0 && v <= u128Max) { n++; CheckResultQuiet($"(Half)(UInt128){v}", (Half)(UInt128)v, expected); }
        if (v >= long.MinValue && v <= long.MaxValue) { n++; CheckResultQuiet($"(Half)(nint){v}", (Half)(nint)(long)v, expected); }
        if (v >= 0 && v <= ulong.MaxValue) { n++; CheckResultQuiet($"(Half)(nuint){v}", (Half)(nuint)(ulong)v, expected); }
    }
    Count("Int128, UInt128, nint, nuint to Half checked", n);

    foreach (var bits in all)
    {
        var h = BitConverter.UInt16BitsToHalf(bits);
        var x = Decode(bits);
        var d = (double)h;
        Same($"(Int128){bits:X4}", () => (Int128)h, () => (Int128)d);
        Same($"checked((Int128)){bits:X4}", () => checked((Int128)h), () => checked((Int128)d));
        Same($"(UInt128){bits:X4}", () => (UInt128)h, () => (UInt128)d);
        Same($"checked((UInt128)){bits:X4}", () => checked((UInt128)h), () => checked((UInt128)d));
        CheckIntegral("nint", x, long.MinValue, long.MaxValue, () => (long)(nint)h, () => (long)checked((nint)h));
        CheckIntegral("nuint", x, ulong.MinValue, ulong.MaxValue, () => (ulong)(nuint)h, () => (ulong)checked((nuint)h));
        // The facts the model of double to Int128 and UInt128 states, on the Half values: truncation in range; checked,
        // a throw exactly outside [-2^127, 2^127) and [0, 2^128) (NaN too); unchecked, NaN is 0 and the rest saturates.
        object Wide(Func<object> f) { try { return f(); } catch (OverflowException) { return "throws"; } }
        var t = double.IsFinite(x) ? new BigInteger(Math.Truncate(x)) : BigInteger.Zero;
        var u128 = Wide(() => checked((UInt128)h));
        var expectU = double.IsNaN(x) || double.IsInfinity(x) || x < 0 ? "throws" : (object)(UInt128)t;
        if (!u128.Equals(expectU)) Violation($"checked((UInt128)){x:R} = {u128}, expected {expectU}");
        var i128 = Wide(() => checked((Int128)h));
        var expectI = double.IsNaN(x) || double.IsInfinity(x) ? "throws" : (object)(Int128)t;
        if (!i128.Equals(expectI)) Violation($"checked((Int128)){x:R} = {i128}, expected {expectI}");
        var uu = (UInt128)h;
        var expectUu = double.IsNaN(x) ? UInt128.Zero : x <= 0 || double.IsNegativeInfinity(x) ? UInt128.Zero : double.IsPositiveInfinity(x) ? UInt128.MaxValue : (UInt128)t;
        if (uu != expectUu) Violation($"(UInt128){x:R} = {uu}, expected {expectUu}");
        var ii = (Int128)h;
        var expectIi = double.IsNaN(x) ? Int128.Zero : double.IsPositiveInfinity(x) ? Int128.MaxValue : double.IsNegativeInfinity(x) ? Int128.MinValue : (Int128)t;
        if (ii != expectIi) Violation($"(Int128){x:R} = {ii}, expected {expectIi}");
    }
    Count("Half to Int128, UInt128, nint, nuint checked", 65536);

    void Same(string what, Func<object> a, Func<object> b)
    {
        object Run(Func<object> f) { try { return f(); } catch (OverflowException) { return "OverflowException"; } }
        var ra = Run(a);
        var rb = Run(b);
        if (!ra.Equals(rb)) Violation($"{what}: {ra} but through double {rb}");
    }
}

// ---- the reference -------------------------------------------------------------------------------------------

static bool SameDouble(double a, double b) =>
    double.IsNaN(a) ? double.IsNaN(b) : BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

// The exact value of a binary16 bit pattern.
static double Decode(ushort bits)
{
    var sign = (bits & 0x8000) != 0 ? -1.0 : 1.0;
    var exponent = (bits >> 10) & 0x1F;
    var fraction = bits & 0x3FF;
    if (exponent == 0x1F) return fraction == 0 ? sign * double.PositiveInfinity : double.NaN;
    var value = exponent == 0 ? fraction * Math.Pow(2, -24) : (1024 + fraction) * Math.Pow(2, exponent - 25);
    return sign * value; // -0.0 for the negative zero
}

// An exact double rounded to binary16: to nearest, ties to even; at or beyond 65520 (the tie of 65504 and 2^16) infinity.
static double RoundToHalf(double d)
{
    if (double.IsNaN(d)) return double.NaN;
    if (double.IsInfinity(d)) return d;
    var negative = double.IsNegative(d);
    var bits = BitConverter.DoubleToInt64Bits(Math.Abs(d));
    var e = (int)(bits >> 52);
    var m = (ulong)(bits & 0xFFFFFFFFFFFFFL);
    if (e == 0) e = 1; else m |= 1UL << 52;
    // value = m * 2^(e - 1075)
    var e2 = e - 1075;
    if (m == 0) return negative ? -0.0 : 0.0;
    var top = 63 - BitOperations.LeadingZeroCount(m) + e2; // floor(log2 value)
    var q = Math.Max(top, -14) - 10; // the quantum of binary16 at this size is 2^q
    var shift = q - e2;
    ulong n;
    if (shift <= 0) n = m << -shift;
    else if (shift >= 60) n = 0; // m < 2^53 <= half of 2^shift... far below half a quantum: rounds to 0
    else
    {
        n = m >> shift;
        var rem = m & ((1UL << shift) - 1);
        var half = 1UL << (shift - 1);
        if (rem > half || (rem == half && (n & 1) == 1)) n++;
    }
    var result = n * Math.Pow(2, q);
    if (result >= 65536) result = double.PositiveInfinity;
    return negative ? -result : result;
}

// num / den (den > 0 or not) rounded to binary16 exactly.
static double RoundRationalToHalf(BigInteger num, BigInteger den)
{
    if (den.Sign < 0) { num = -num; den = -den; }
    var negative = num.Sign < 0;
    num = BigInteger.Abs(num);
    if (num.IsZero) return negative ? -0.0 : 0.0;
    // floor(log2(num/den))
    var top = (int)(num.GetBitLength() - den.GetBitLength());
    if ((top >= 0 ? num >> top : num << -top) < den) top--;
    var q = Math.Max(top, -14) - 10;
    // n = round(num / (den * 2^q))
    BigInteger scaledNum = q >= 0 ? num : num << -q;
    BigInteger scaledDen = q >= 0 ? den << q : den;
    var n = BigInteger.DivRem(scaledNum, scaledDen, out var rem);
    var twice = rem * 2;
    if (twice > scaledDen || (twice == scaledDen && !n.IsEven)) n++;
    var result = (double)n * Math.Pow(2, q);
    if (result >= 65536) result = double.PositiveInfinity;
    return negative ? -result : result;
}

static (BigInteger Num, BigInteger Den) Rational(double d)
{
    var bits = BitConverter.DoubleToInt64Bits(d);
    var negative = bits < 0;
    var e = (int)((bits >> 52) & 0x7FF);
    var m = (long)(bits & 0xFFFFFFFFFFFFFL);
    if (e == 0) e = 1; else m |= 1L << 52;
    var e2 = e - 1075;
    BigInteger num = m;
    BigInteger den = BigInteger.One;
    if (e2 >= 0) num <<= e2; else den <<= -e2;
    return (negative ? -num : num, den);
}

static (BigInteger Num, BigInteger Den) DecimalRational(decimal m)
{
    var parts = decimal.GetBits(m);
    var mag = ((BigInteger)(uint)parts[2] << 64) | ((BigInteger)(uint)parts[1] << 32) | (uint)parts[0];
    var scale = (parts[3] >> 16) & 0xFF;
    if (parts[3] < 0) mag = -mag;
    return (mag, BigInteger.Pow(10, scale));
}

static IEnumerable<ushort> Specials() =>
    new ushort[] { 0x0000, 0x8000, 0x0001, 0x8001, 0x03FF, 0x0400, 0x3C00, 0xBC00, 0x3C01, 0x7BFF, 0xFBFF, 0x7C00, 0xFC00, 0x7E00, 0xFE00, 0x7C01, 0x4000, 0x3800, 0x1400 };
