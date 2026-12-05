// Checks the facts the analyzer states about Math, MathF, double and float members (#199) against the runtime it runs
// on. Every line it prints that starts with "VIOLATION" is a case where the model would be unsound on this machine.
// Usage: FloatMath [cases] [seed]. The checksum lines let two runtimes be compared: equal checksums mean the functions
// gave bit-identical results on every input.
using System.Numerics;

var cases = args.Length > 0 ? int.Parse(args[0]) : 200_000;
var rng = new Random(args.Length > 1 ? int.Parse(args[1]) : 199);
var violations = 0;
var counts = new SortedDictionary<string, long>();
var checksums = new SortedDictionary<string, ulong>();

void Violation(string what)
{
    if (violations++ < 60) Console.WriteLine("VIOLATION " + what);
}

void Fact(bool holds, string name, string where)
{
    counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
    if (!holds) Violation($"{name}: {where}");
}

void Sum(string fn, double r)
{
    var bits = double.IsNaN(r) ? 0x7FF8000000000000UL : (ulong)BitConverter.DoubleToInt64Bits(r);
    checksums[fn] = (checksums.TryGetValue(fn, out var c) ? c : 1469598103934665603UL) * 1099511628211UL ^ bits;
}

Console.WriteLine($"Runtime {Environment.Version}, {cases} random cases per type");
foreach (var k in new[] { Kind.Double, Kind.Single })
{
    var special = Specials(k).ToArray();
    foreach (var x in special)
    {
        CheckUnary(k, x);
        foreach (var y in special) CheckBinary(k, x, y);
        foreach (var n in new[] { int.MinValue, -2200, -1100, -1075, -1074, -1023, -1022, -150, -149, -127, -126, -1, 0, 1, 52, 127, 128, 1023, 1024, 2200, int.MaxValue })
            CheckScaleB(k, x, n);
    }

    for (var c = 0; c < cases; c++)
    {
        var x = Random(k);
        var y = Random(k);
        CheckUnary(k, x);
        CheckBinary(k, x, y);
        CheckBinary(k, x, special[rng.Next(special.Length)]);
        CheckScaleB(k, x, rng.Next(4) switch { 0 => rng.Next(-60, 60), 1 => rng.Next(-1200, 1200), 2 => rng.Next(int.MinValue, int.MaxValue), _ => rng.Next(-160, 160) });
    }
}

foreach (var (k, v) in counts) Console.WriteLine($"fact {k}: {v}");
foreach (var (k, v) in checksums) Console.WriteLine($"checksum {k}: {v:X16}");
Console.WriteLine(violations == 0 ? "OK: no violation" : $"{violations} violations");
return violations == 0 ? 0 : 1;

// ---- inputs ----------------------------------------------------------------------------------------------------

IEnumerable<double> Specials(Kind k)
{
    double[] common =
    [
        double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0.0, -0.0, 1, -1, 0.5, -0.5, 2, -2, 3, -3, 10, -10, 0.1,
        1.5, -1.5, 2.5, -2.5, 1e-310, -1e-310, double.Epsilon, -double.Epsilon, 1e-45, float.Epsilon, double.MaxValue, -double.MaxValue,
        float.MaxValue, 1e300, -1e300, 1e38, 709, 709.78, 710, 710.5, -708, -745, -746, 88, 88.7, 89, 89.5, -87, -103, -104, 1e16, 1e22,
        Math.PI, -Math.PI, Math.PI / 2, -Math.PI / 2, Math.E, MathF.PI, -MathF.PI, MathF.PI / 2, 1.0000000000000002, 0.9999999999999999,
        1.0000001, 0.99999994, 4503599627370497, 1e15 + 0.5, 0.49999999999999994, 1e10, 1e-5, 123.456, -0.001,
    ];
    foreach (var v in common)
    {
        var w = k.Round(v);
        yield return w;
        yield return k.Up(w);
        yield return k.Down(w);
    }
}

double Random(Kind k)
{
    switch (rng.Next(6))
    {
        case 0: return k.Round(BitConverter.Int64BitsToDouble(rng.NextInt64()));
        case 1: return k.Round((rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-8, 9)));
        case 2: return k.Round(rng.Next(-2000, 2000) / 8.0);
        case 3: return k.Round((rng.NextDouble() - 0.5) * 2 * (k.IsSingle ? 100 : 800));
        case 4: return k.Round(Math.Round(rng.NextDouble() * 1000, rng.Next(0, 5)) * (rng.Next(2) == 0 ? 1 : -1));
        default: return k.Round((rng.NextDouble() - 0.5) * 4);
    }
}

// ---- the facts -------------------------------------------------------------------------------------------------

void CheckUnary(Kind k, double x)
{
    var w = $"{k.Name} x={Show(x)}";
    bool nan(double v) => double.IsNaN(v);
    bool inf(double v) => double.IsInfinity(v);
    bool zero(double v) => v == 0;
    bool same(double a, double b) => nan(a) ? nan(b) : BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
    bool pos(double v) => !nan(v) && !double.IsNegative(v); // sign bit clear: +0, positive, +Infinity

    var r = k.Exp(x); Sum(k.Name + ".Exp", r);
    Fact(!nan(x) || nan(r), "Exp NaN", w);
    Fact(x != double.PositiveInfinity || r == double.PositiveInfinity, "Exp +Inf", w);
    Fact(x != double.NegativeInfinity || same(r, 0.0), "Exp -Inf", w);
    Fact(!zero(x) || r == 1, "Exp 0", w);
    Fact(nan(x) || pos(r), "Exp positive", w);
    Fact(!(x <= k.ExpFinite) || !inf(r), "Exp finite", w);
    Fact(!(x >= k.ExpNonZero) || r > 0, "Exp nonzero", w);
    Fact(!(x >= k.Margin) || r >= 1, "Exp >= 1", w);
    Fact(!(x <= -k.Margin) || r <= 1, "Exp <= 1", w);

    foreach (var (name, f) in new (string, Func<double, double>)[] { ("Log", k.Log), ("Log2", k.Log2), ("Log10", k.Log10) })
    {
        r = f(x); Sum(k.Name + "." + name, r);
        Fact(!(nan(x) || x < 0) || nan(r), name + " NaN", w);
        Fact(!zero(x) || r == double.NegativeInfinity, name + " 0", w);
        Fact(x != double.PositiveInfinity || r == double.PositiveInfinity, name + " +Inf", w);
        Fact(x != 1 || zero(r), name + " 1", w);
        Fact(!(x > 0 && !inf(x)) || (!nan(r) && !inf(r)), name + " finite", w);
        Fact(!(x >= 1 + k.Margin) || r > 0, name + " > 0", w);
        Fact(!(x > 0 && x <= 1 - k.Margin) || r < 0, name + " < 0", w);
    }

    r = k.Sin(x); Sum(k.Name + ".Sin", r);
    Fact(!(nan(x) || inf(x)) || nan(r), "Sin NaN", w);
    Fact(nan(x) || inf(x) || (r >= -1 && r <= 1), "Sin range", w);
    Fact(!zero(x) || same(r, x), "Sin 0", w);
    Fact(!(x > 0 && x <= 3) || r >= 0, "Sin sign+", w);
    Fact(!(x < 0 && x >= -3) || r <= 0, "Sin sign-", w);

    r = k.Cos(x); Sum(k.Name + ".Cos", r);
    Fact(!(nan(x) || inf(x)) || nan(r), "Cos NaN", w);
    Fact(nan(x) || inf(x) || (r >= -1 && r <= 1), "Cos range", w);
    Fact(!zero(x) || r == 1, "Cos 0", w);
    Fact(!(x >= -1.5 && x <= 1.5) || r > 0, "Cos positive", w);

    r = k.Tan(x); Sum(k.Name + ".Tan", r);
    Fact(!(nan(x) || inf(x)) || nan(r), "Tan NaN", w);
    Fact(nan(x) || inf(x) || (!nan(r) && !inf(r)), "Tan finite", w);
    Fact(!zero(x) || same(r, x), "Tan 0", w);
    Fact(!(x > 0 && x <= 1.5) || r >= 0, "Tan sign+", w);
    Fact(!(x < 0 && x >= -1.5) || r <= 0, "Tan sign-", w);

    r = k.Asin(x); Sum(k.Name + ".Asin", r);
    Fact(!(nan(x) || x > 1 || x < -1) || nan(r), "Asin NaN", w);
    Fact(!(x >= -1 && x <= 1) || (r >= -Kind.HalfPiBound && r <= Kind.HalfPiBound), "Asin range", w);
    Fact(!zero(x) || same(r, x), "Asin 0", w);
    Fact(!(x > 0 && x <= 1) || r >= 0, "Asin sign+", w);
    Fact(!(x < 0 && x >= -1) || r <= 0, "Asin sign-", w);

    r = k.Acos(x); Sum(k.Name + ".Acos", r);
    Fact(!(nan(x) || x > 1 || x < -1) || nan(r), "Acos NaN", w);
    Fact(!(x >= -1 && x <= 1) || (pos(r) && r <= Kind.PiBound), "Acos range", w);
    Fact(x != 1 || same(r, 0.0), "Acos 1", w);

    r = k.Atan(x); Sum(k.Name + ".Atan", r);
    Fact(!nan(x) || nan(r), "Atan NaN", w);
    Fact(nan(x) || (r >= -Kind.HalfPiBound && r <= Kind.HalfPiBound), "Atan range", w);
    Fact(!zero(x) || same(r, x), "Atan 0", w);
    Fact(!(x > 0) || r >= 0, "Atan sign+", w);
    Fact(!(x < 0) || r <= 0, "Atan sign-", w);

    r = k.Sinh(x); Sum(k.Name + ".Sinh", r);
    Fact(!nan(x) || nan(r), "Sinh NaN", w);
    Fact(!(zero(x) || inf(x)) || same(r, x), "Sinh 0 and Inf", w);
    Fact(!(x > 0) || r >= 0, "Sinh sign+", w);
    Fact(!(x < 0) || r <= 0, "Sinh sign-", w);
    Fact(!(x >= -k.SinhFinite && x <= k.SinhFinite) || !inf(r), "Sinh finite", w);

    r = k.Cosh(x); Sum(k.Name + ".Cosh", r);
    Fact(!nan(x) || nan(r), "Cosh NaN", w);
    Fact(!inf(x) || r == double.PositiveInfinity, "Cosh Inf", w);
    Fact(!zero(x) || r == 1, "Cosh 0", w);
    Fact(nan(x) || r > 0, "Cosh positive", w);
    Fact(!(x >= k.CoshMargin || x <= -k.CoshMargin) || r >= 1, "Cosh >= 1", w);
    Fact(!(x >= -k.SinhFinite && x <= k.SinhFinite) || !inf(r), "Cosh finite", w);

    r = k.Tanh(x); Sum(k.Name + ".Tanh", r);
    Fact(!nan(x) || nan(r), "Tanh NaN", w);
    Fact(!zero(x) || same(r, x), "Tanh 0", w);
    Fact(x != double.PositiveInfinity || r == 1, "Tanh +Inf", w);
    Fact(x != double.NegativeInfinity || r == -1, "Tanh -Inf", w);
    Fact(nan(x) || (r >= -1 && r <= 1), "Tanh range", w);
    Fact(!(x > 0) || r >= 0, "Tanh sign+", w);
    Fact(!(x < 0) || r <= 0, "Tanh sign-", w);

    r = k.Cbrt(x); Sum(k.Name + ".Cbrt", r);
    Fact(!nan(x) || nan(r), "Cbrt NaN", w);
    Fact(!(zero(x) || inf(x)) || same(r, x), "Cbrt 0 and Inf", w);
    Fact(!(x > 0) || r > 0, "Cbrt sign+", w);
    Fact(!(x < 0) || r < 0, "Cbrt sign-", w);
    Fact(nan(x) || inf(x) || !inf(r), "Cbrt finite", w);

    // ILogB: exact.
    var e = k.ILogB(x); Sum(k.Name + ".ILogB", e);
    Fact(e == ILogBReference(x), "ILogB exact", w);

    // BitIncrement and BitDecrement: exact.
    r = k.BitIncrement(x); Sum(k.Name + ".BitIncrement", r);
    Fact(same(r, nan(x) ? x : x == double.PositiveInfinity ? x : x == double.NegativeInfinity ? -k.Max : zero(x) ? k.Epsilon : k.Up(x)), "BitIncrement exact", w);
    r = k.BitDecrement(x); Sum(k.Name + ".BitDecrement", r);
    Fact(same(r, nan(x) ? x : x == double.NegativeInfinity ? x : x == double.PositiveInfinity ? k.Max : zero(x) ? -k.Epsilon : k.Down(x)), "BitDecrement exact", w);

    // Round with digits: the bounds every runtime meets; with 0 digits it is Round(x, mode).
    for (var d = 0; d <= k.MaxDigits; d++)
    {
        var mode = (MidpointRounding)rng.Next(5);
        r = k.RoundDigits(x, d, mode); Sum(k.Name + ".Round(digits)", r);
        var wd = $"{w} digits={d} mode={mode} r={Show(r)}";
        Fact(!(nan(x) || inf(x) || zero(x)) || same(r, x), "Round(digits) NaN, Inf and 0", wd);
        Fact(!(x > 0 && !inf(x)) || (r >= 0 && !inf(r)), "Round(digits) sign+", wd);
        Fact(!(x < 0 && !inf(x)) || (r <= 0 && !inf(r)), "Round(digits) sign-", wd);
        Fact(nan(x) || inf(x) || RoundWithinBound(k, x, r, d, mode), "Round(digits) bound", wd);
        Fact(d != 0 || same(r, k.RoundMode(x, mode)), "Round(0 digits) is Round(mode)", wd);
    }
}

void CheckBinary(Kind k, double x, double y)
{
    var w = $"{k.Name} x={Show(x)} y={Show(y)}";
    bool nan(double v) => double.IsNaN(v);
    bool inf(double v) => double.IsInfinity(v);
    bool zero(double v) => v == 0;
    bool same(double a, double b) => nan(a) ? nan(b) : BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);
    bool pos(double v) => !nan(v) && !double.IsNegative(v);

    var r = k.Pow(x, y); Sum(k.Name + ".Pow", r);
    Fact(!zero(y) || r == 1, "Pow y=0", w);
    Fact(x != 1 || r == 1, "Pow x=1", w);
    Fact(zero(y) || x == 1 || !(nan(x) || nan(y)) || nan(r), "Pow NaN", w);
    Fact(!(x > 0 && !nan(y)) || pos(r), "Pow positive", w);
    Fact(!(x < 0 && !inf(x) && !inf(y) && !nan(y) && y != Math.Round(y)) || nan(r), "Pow negative base", w);
    Fact(!(x == -1 && inf(y)) || r == 1, "Pow -1 and Inf", w);
    Fact(!(zero(x) && y > 0) || zero(r), "Pow 0 y>0", w);
    Fact(!(zero(x) && y < 0) || inf(r), "Pow 0 y<0", w);
    Fact(!(x == double.PositiveInfinity && y > 0) || r == double.PositiveInfinity, "Pow +Inf y>0", w);
    Fact(!(x == double.PositiveInfinity && y < 0) || same(r, 0.0), "Pow +Inf y<0", w);

    r = k.Atan2(x, y); Sum(k.Name + ".Atan2", r);
    Fact(!(nan(x) || nan(y)) || nan(r), "Atan2 NaN", w);
    Fact(nan(x) || nan(y) || (r >= -Kind.PiBound && r <= Kind.PiBound), "Atan2 range", w);
    Fact(nan(x) || nan(y) || double.IsNegative(r) == double.IsNegative(x), "Atan2 sign", w);
    Fact(!(zero(x) && pos(y)) || same(r, x), "Atan2 0 and x>=+0", w);

    r = k.Hypot(x, y); Sum(k.Name + ".Hypot", r);
    Fact(!(inf(x) || inf(y)) || r == double.PositiveInfinity, "Hypot Inf", w);
    Fact(inf(x) || inf(y) || !(nan(x) || nan(y)) || nan(r), "Hypot NaN", w);
    Fact(nan(x) || nan(y) || pos(r), "Hypot positive", w);
    Fact(!(zero(y) && !nan(x)) || same(r, Math.Abs(x)), "Hypot y=0", w);
    Fact(!(zero(x) && !nan(y)) || same(r, Math.Abs(y)), "Hypot x=0", w);
    Fact(!(Math.Abs(x) <= k.HypotFinite && Math.Abs(y) <= k.HypotFinite) || !inf(r), "Hypot finite", w);

    // CopySign, MaxNumber, MinNumber: exact (a NaN's sign bit is not modelled: CopySign by a NaN is either sign).
    r = k.CopySign(x, y); Sum(k.Name + ".CopySign", r);
    var magnitude = Math.Abs(x);
    Fact(nan(x) ? nan(r) : nan(y) ? (same(r, magnitude) || same(r, -magnitude)) : same(r, double.IsNegative(y) ? -magnitude : magnitude), "CopySign exact", w);
    r = k.MaxNumber(x, y); Sum(k.Name + ".MaxNumber", r);
    Fact(same(r, nan(x) ? y : nan(y) ? x : x > y ? x : y > x ? y : double.IsNegative(y) ? x : y), "MaxNumber exact", w);
    r = k.MinNumber(x, y); Sum(k.Name + ".MinNumber", r);
    Fact(same(r, nan(x) ? y : nan(y) ? x : x < y ? x : y < x ? y : double.IsNegative(x) ? x : y), "MinNumber exact", w);
}

void CheckScaleB(Kind k, double x, int n)
{
    var r = k.ScaleB(x, n); Sum(k.Name + ".ScaleB", r);
    var expected = double.IsNaN(x) || double.IsInfinity(x) || x == 0 ? x : k.ScaleReference(x, n);
    var same = double.IsNaN(expected) ? double.IsNaN(r) : BitConverter.DoubleToInt64Bits(r) == BitConverter.DoubleToInt64Bits(expected);
    Fact(same, "ScaleB exact", $"{k.Name} x={Show(x)} n={n} r={Show(r)} expected={Show(expected)}");
}

static int ILogBReference(double x)
{
    if (double.IsNaN(x) || double.IsInfinity(x)) return int.MaxValue;
    if (x == 0) return int.MinValue;
    var (m, e) = Ref.Exact(x); // |x| = m * 2^e, m odd
    return e + (int)m.GetBitLength() - 1;
}

/// <summary>|r - x| &lt;= u (1 + 2^-(p-1)) + 2^-(p-2) |x|, with u = 10^-d (half that for the nearest modes), p the precision.</summary>
static bool RoundWithinBound(Kind k, double x, double r, int d, MidpointRounding mode)
{
    // Scale everything by 2^1200 * 10^d * 2 so it is an integer.
    BigInteger Scaled(double v)
    {
        if (v == 0) return BigInteger.Zero;
        var (m, e) = Ref.Exact(v);
        var s = m * BigInteger.Pow(10, d) * 2 << (e + 1200);
        return v < 0 ? -s : s;
    }

    var diff = BigInteger.Abs(Scaled(r) - Scaled(x));
    var unit = (BigInteger.One << 1201) * (mode is MidpointRounding.ToEven or MidpointRounding.AwayFromZero ? 1 : 2); // u scaled
    var p = k.IsSingle ? 24 : 53;
    // diff <= unit + unit / 2^(p-1) + |x| / 2^(p-2), times 2^p to stay in integers.
    var lhs = diff << p;
    var rhs = (unit << p) + (unit << 1) + (BigInteger.Abs(Scaled(x)) << 2);
    return lhs <= rhs;
}

static string Show(double v) =>
    double.IsNaN(v) ? "NaN" : v == 0 && double.IsNegative(v) ? "-0" : v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

/// <summary>double or float: the functions under test and the constants of the facts.</summary>
sealed class Kind
{
    public static readonly Kind Double = new(false);
    public static readonly Kind Single = new(true);

    private Kind(bool single) => IsSingle = single;

    public bool IsSingle { get; }
    public string Name => IsSingle ? "float" : "double";

    // Bounds above pi and pi/2 by about 2e-6 relative: some 30 units in the last place of float, so far more than any libm's error.
    public const double PiBound = 3.1416;
    public const double HalfPiBound = 1.5708;
    // Thresholds kept away from the point where the exact result crosses 1 (or 0), so an error of a few units in the
    // last place cannot cross it either.
    public double Margin => IsSingle ? 1e-3 : 1e-6;
    public double CoshMargin => IsSingle ? 0.1 : 1e-3;
    public double ExpFinite => IsSingle ? 88 : 709;
    public double ExpNonZero => IsSingle ? -87 : -708;
    public double SinhFinite => IsSingle ? 88 : 709;
    public double HypotFinite => IsSingle ? 1e37 : 1e307;
    public int MaxDigits => IsSingle ? 6 : 15;
    public double Max => IsSingle ? float.MaxValue : double.MaxValue;
    public double Epsilon => IsSingle ? float.Epsilon : double.Epsilon;

    public double Round(double v) => IsSingle ? (float)v : v;
    public double Up(double v) => IsSingle ? MathF.BitIncrement((float)v) : Math.BitIncrement(v);
    public double Down(double v) => IsSingle ? MathF.BitDecrement((float)v) : Math.BitDecrement(v);

    private double F(Func<float, float> f, Func<double, double> d, double x) => IsSingle ? f((float)x) : d(x);
    private double F2(Func<float, float, float> f, Func<double, double, double> d, double x, double y) => IsSingle ? f((float)x, (float)y) : d(x, y);

    public double Exp(double x) => F(MathF.Exp, Math.Exp, x);
    public double Log(double x) => F(MathF.Log, Math.Log, x);
    public double Log2(double x) => F(MathF.Log2, Math.Log2, x);
    public double Log10(double x) => F(MathF.Log10, Math.Log10, x);
    public double Sin(double x) => F(MathF.Sin, Math.Sin, x);
    public double Cos(double x) => F(MathF.Cos, Math.Cos, x);
    public double Tan(double x) => F(MathF.Tan, Math.Tan, x);
    public double Asin(double x) => F(MathF.Asin, Math.Asin, x);
    public double Acos(double x) => F(MathF.Acos, Math.Acos, x);
    public double Atan(double x) => F(MathF.Atan, Math.Atan, x);
    public double Sinh(double x) => F(MathF.Sinh, Math.Sinh, x);
    public double Cosh(double x) => F(MathF.Cosh, Math.Cosh, x);
    public double Tanh(double x) => F(MathF.Tanh, Math.Tanh, x);
    public double Cbrt(double x) => F(MathF.Cbrt, Math.Cbrt, x);
    public double BitIncrement(double x) => F(MathF.BitIncrement, Math.BitIncrement, x);
    public double BitDecrement(double x) => F(MathF.BitDecrement, Math.BitDecrement, x);
    public int ILogB(double x) => IsSingle ? MathF.ILogB((float)x) : Math.ILogB(x);
    public double Pow(double x, double y) => F2(MathF.Pow, Math.Pow, x, y);
    public double Atan2(double y, double x) => F2(MathF.Atan2, Math.Atan2, y, x);
    public double Hypot(double x, double y) => F2(float.Hypot, double.Hypot, x, y);
    public double CopySign(double x, double y) => F2(MathF.CopySign, Math.CopySign, x, y);
    public double MaxNumber(double x, double y) => F2(float.MaxNumber, double.MaxNumber, x, y);
    public double MinNumber(double x, double y) => F2(float.MinNumber, double.MinNumber, x, y);
    public double ScaleB(double x, int n) => IsSingle ? MathF.ScaleB((float)x, n) : Math.ScaleB(x, n);
    public double RoundDigits(double x, int d, MidpointRounding m) => IsSingle ? MathF.Round((float)x, d, m) : Math.Round(x, d, m);
    public double RoundMode(double x, MidpointRounding m) => IsSingle ? MathF.Round((float)x, m) : Math.Round(x, m);

    /// <summary>x * 2^n rounded once to nearest, ties to even, in this type (subnormals and overflow included).</summary>
    /// <summary>2^e for -1074 &lt;= e &lt;= 1023, built from its bits.</summary>
    private static double Pow2(int e) =>
        e >= -1022 ? BitConverter.Int64BitsToDouble((long)(e + 1023) << 52) : BitConverter.Int64BitsToDouble(1L << (e + 1074));

    public double ScaleReference(double x, int n)
    {
        var (m, e) = Ref.Exact(x);
        var p = IsSingle ? 24 : 53;
        var emin = IsSingle ? -149 : -1074; // the exponent of the least subnormal
        var emax = IsSingle ? 128 : 1024; // 2^emax overflows
        var exp = (long)e + n;
        // Normalise m to p bits, keeping the bits shifted out for rounding.
        var len = (long)m.GetBitLength();
        var shift = Math.Max(len - p, emin - exp); // drop this many low bits
        var q = m;
        if (shift > 0)
        {
            if (shift > len + 1) q = 0;
            else
            {
                var s = (int)shift;
                q = m >> s;
                var rem = m - (q << s);
                var half = BigInteger.One << (s - 1);
                if (rem > half || (rem == half && !q.IsEven)) q += 1;
            }
            exp += shift;
        }
        double magnitude;
        if (q.IsZero) magnitude = 0;
        else if (exp + (long)q.GetBitLength() > emax) magnitude = double.PositiveInfinity;
        else magnitude = (double)q * Pow2((int)exp); // exact: the value is representable
        if (IsSingle) magnitude = (float)magnitude; // exact: q has at most 24 bits and the exponent is in range
        return x < 0 ? -magnitude : magnitude;
    }
}

static class Ref
{
    /// <summary>|x| as m * 2^e with m a positive integer.</summary>
    public static (BigInteger M, int E) Exact(double x)
    {
        var bits = BitConverter.DoubleToInt64Bits(x);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var fraction = bits & 0xFFFFFFFFFFFFFL;
        return exponent == 0 ? (fraction, -1074) : (fraction | (1L << 52), exponent - 1075);
    }
}
