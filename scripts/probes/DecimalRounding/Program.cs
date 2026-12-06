// Checks the decimal rounding model of #143, #163 and #228 against the runtime it runs on. Every line it prints that
// starts with "VIOLATION" is a case where the model would be unsound. Usage: DecimalRounding [cases] [seed].
using System.Numerics;
using Verifiable.Contracts;

var cases = args.Length > 0 ? int.Parse(args[0]) : 200_000;
var rng = new Random(args.Length > 1 ? int.Parse(args[1]) : 163);
var two96 = BigInteger.One << 96;
var violations = 0;
var counts = new Dictionary<string, long>();
void Count(string what) => counts[what] = counts.TryGetValue(what, out var n) ? n + 1 : 1;
void Violation(string what)
{
    if (violations++ < 50) Console.WriteLine("VIOLATION " + what);
    Count("violation");
}

Console.WriteLine($"Runtime {Environment.Version}, {cases} cases");
for (var c = 0; c < cases; c++)
{
    var a = RandomDecimal();
    var b = RandomDecimal();
    CheckSum(a, b, subtract: false);
    CheckSum(a, b, subtract: true);
    CheckProduct(a, b);
    if (b != 0m) CheckQuotient(a, b);
    if (c % 20 == 0) CheckSpecSum();
    CheckRoundingFunctions(a);
    CheckBoxedOperation();
    CheckGridComparison();
}

foreach (var (k, v) in counts.OrderBy(p => p.Key)) Console.WriteLine($"{k}: {v}");
Console.WriteLine(violations == 0 ? "OK: no violation" : $"{violations} violations");
return violations == 0 ? 0 : 1;

// ---- the cases -------------------------------------------------------------------------------------------------

void CheckSum(decimal a, decimal b, bool subtract)
{
    var (an, asc) = Units(a);
    var (bn, bsc) = Units(b);
    var s = Math.Max(asc, bsc);
    var exactUnits = an * BigInteger.Pow(10, s - asc) + (subtract ? -1 : 1) * bn * BigInteger.Pow(10, s - bsc);
    var expected = Rho(exactUnits, BigInteger.Pow(10, s));
    var name = subtract ? "a - b" : "a + b";
    decimal? actual;
    try { actual = subtract ? a - b : a + b; } catch (OverflowException) { actual = null; }
    CheckRounding(name, a, b, exactUnits, BigInteger.Pow(10, s), expected, actual);
    if (actual is null) return;

    // Value, not representation: the same operands with trailing zeros added give the same value.
    var a2 = WithTrailingZeros(a);
    var b2 = WithTrailingZeros(b);
    var again = subtract ? a2 - b2 : a2 + b2;
    if (again != actual) Violation($"{name} depends on the representation: {a} {b} -> {actual}, {a2} {b2} -> {again}");

    // The static criterion (#163): both are multiples of 10^-s and |a| + |b| <= B, B * 10^s < 2^96 => exact.
    var bound = CeilAbs(a) + CeilAbs(b);
    if (bound * BigInteger.Pow(10, s) < two96)
    {
        Count($"{name} exact by the criterion");
        if (Units(actual.Value) is var (rn, rs) && rn * BigInteger.Pow(10, s) != exactUnits * BigInteger.Pow(10, rs))
            Violation($"{name} criterion said exact: {a} {b} -> {actual}");
    }

    // Within half a unit of the last kept digit, so within 0.5 of the exact value.
    var (rn2, rs2) = Units(actual.Value);
    if (BigInteger.Abs(rn2 * BigInteger.Pow(10, s) - exactUnits * BigInteger.Pow(10, rs2)) * 2 > BigInteger.Pow(10, s + rs2))
        Violation($"{name} is more than 0.5 from the exact value: {a} {b} -> {actual}");

    // Grid points: never crosses 0, a, b (a - b: -b), or any other decimal.
    var exact = (exactUnits, BigInteger.Pow(10, s));
    CheckIntegerBounds(name, exact, actual.Value);
    foreach (var p in new[] { 0m, a, subtract ? -b : b, RandomDecimal(), Near(actual.Value) })
        CheckPoint(name, a, b, exact, actual.Value, p);
}

void CheckProduct(decimal a, decimal b)
{
    var (an, asc) = Units(a);
    var (bn, bsc) = Units(b);
    var denominator = BigInteger.Pow(10, asc + bsc);
    var expected = Rho(an * bn, denominator);
    decimal? actual;
    try { actual = a * b; } catch (OverflowException) { actual = null; }
    CheckRounding("a * b", a, b, an * bn, denominator, expected, actual);
    if (actual is null) return;
    if (asc + bsc <= 28 && CeilAbs(a) * CeilAbs(b) * BigInteger.Pow(10, asc + bsc) < two96)
    {
        Count("a * b exact by the criterion");
        if (!SameValue(actual.Value, an * bn, denominator))
            Violation($"a * b criterion said exact: {a} {b} -> {actual}");
    }
    CheckIntegerBounds("a * b", (an * bn, denominator), actual.Value);
}

void CheckQuotient(decimal a, decimal b)
{
    var (an, asc) = Units(a);
    var (bn, bsc) = Units(b);
    // a / b = (an / 10^asc) / (bn / 10^bsc) = an * 10^bsc / (bn * 10^asc)
    var num = an * BigInteger.Pow(10, bsc);
    var den = bn * BigInteger.Pow(10, asc);
    if (den.Sign < 0) { num = -num; den = -den; }
    var expected = Rho(num, den);
    decimal? actual;
    try { actual = a / b; } catch (OverflowException) { actual = null; }
    CheckRounding("a / b", a, b, num, den, expected, actual);
    if (actual is null) return;
    CheckIntegerBounds("a / b", (num, den), actual.Value);
    foreach (var p in new[] { 0m, a, b, RandomDecimal() })
        CheckPoint("a / b", a, b, (num, den), actual.Value, p);
}

// The model: the result is a function of the exact value (rho), and the operation throws exactly when that overflows.
void CheckRounding(string name, decimal a, decimal b, BigInteger num, BigInteger den, decimal? expected, decimal? actual)
{
    Count(name);
    if (expected is null && actual is null) { Count(name + " overflow"); return; }
    if (expected is null || actual is null || expected.Value != actual.Value)
    {
        Violation($"{name}: {a} {b} -> {(actual?.ToString() ?? "OverflowException")}, rounding of the exact value gives {(expected?.ToString() ?? "overflow")}");
        return;
    }
    if (!SameValue(actual.Value, num, den)) Count(name + " rounded");
    CheckErrorBound(name, a, b, num, den, actual.Value);
}

// #228: a rounded result of size at most M is within (M + 1) / 10^27 of the exact value (M the exact value's ceiling).
// The analyzer states that bound; this checks half of it, (M + 1) / (2 * 10^27): with 10^(k-1) < M + 1 <= 10^k the result
// keeps at least 28 - k places, so it is within 10^k / (2 * 10^28) < (M + 1) / (2 * 10^27).
void CheckErrorBound(string name, decimal a, decimal b, BigInteger num, BigInteger den, decimal actual)
{
    var (rn, rs) = Units(actual);
    var rd = BigInteger.Pow(10, rs);
    // |actual - num/den| <= (M + 1) / (2 * 10^27)  <=>  |rn * den - num * rd| * 2 * 10^27 <= (M + 1) * rd * den
    var m = BigInteger.Abs(num) / den + 1;
    if (BigInteger.Abs(rn * den - num * rd) * 2 * BigInteger.Pow(10, 27) > (m + 1) * rd * den)
        Violation($"{name} is further than (M + 1) / (2 * 10^27) from the exact value: {a} {b} -> {actual}");
    Count("error within (M + 1) / (2 * 10^27)");
}

// #228: decimal.Round, Math.Round, Truncate, Floor and Ceiling. Rounding to d places gives a multiple of 10^-d between
// the floor and the ceiling of the argument, and a multiple of 10^-d (whatever its representation) is left alone.
void CheckRoundingFunctions(decimal x)
{
    var modes = new[] { MidpointRounding.ToEven, MidpointRounding.AwayFromZero, MidpointRounding.ToZero, MidpointRounding.ToNegativeInfinity, MidpointRounding.ToPositiveInfinity };
    var d = rng.Next(0, 29);
    foreach (var mode in modes)
    {
        var r = decimal.Round(x, d, mode);
        if (Math.Round(x, d, mode) != r) Violation($"Math.Round and decimal.Round differ: {x} {d} {mode}");
        CheckRoundedTo("decimal.Round(x, d, mode)", x, d, r);
        // On the grid already: the same value back, also with trailing zeros.
        var g = WithTrailingZeros(r);
        if (decimal.Round(g, d, mode) != g) Violation($"decimal.Round moves a value already on the grid: {g} {d} {mode} -> {decimal.Round(g, d, mode)}");
        Count("decimal.Round of a value on its grid");
    }
    CheckRoundedTo("decimal.Round(x, d)", x, d, decimal.Round(x, d));
    CheckRoundedTo("Math.Round(x)", x, 0, Math.Round(x));
    CheckRoundedTo("decimal.Truncate(x)", x, 0, decimal.Truncate(x));
    CheckRoundedTo("decimal.Floor(x)", x, 0, decimal.Floor(x));
    CheckRoundedTo("decimal.Ceiling(x)", x, 0, decimal.Ceiling(x));
    var whole = WithTrailingZeros(decimal.Truncate(x));
    if (decimal.Truncate(whole) != whole || decimal.Floor(whole) != whole || decimal.Ceiling(whole) != whole || Math.Round(whole) != whole)
        Violation($"Truncate, Floor, Ceiling or Round moves an integer: {whole}");
    // Banker's rounding is the default.
    var tie = decimal.Round(x, d, MidpointRounding.AwayFromZero) - decimal.Round(x, d, MidpointRounding.ToZero);
    if (tie != 0m && decimal.Round(x, d) != decimal.Round(x, d, MidpointRounding.ToEven)) Violation($"decimal.Round(x, d) is not ToEven: {x} {d}");
}

void CheckRoundedTo(string name, decimal x, int d, decimal r)
{
    Count(name);
    var (n, s) = Units(r);
    // A multiple of 10^-d: n * 10^d divisible by 10^s.
    if (s > d && !(n * BigInteger.Pow(10, d) % BigInteger.Pow(10, s)).IsZero) Violation($"{name} is not a multiple of 10^-{d}: {x} -> {r}");
    var fl = ToBig(decimal.Floor(x));
    var ce = ToBig(decimal.Ceiling(x));
    if (ToBig(decimal.Floor(r)) < fl || ToBig(decimal.Ceiling(r)) > ce) Violation($"{name} leaves [floor, ceiling] of the argument: {x} -> {r}");
}

// #228: the bounds the analyzer computes for l op r from integer bounds of l and r hold for the rounded result.
void CheckBoxedOperation()
{
    BigInteger Bound() => rng.Next(4) switch { 0 => rng.Next(-3, 4), 1 => rng.Next(-1000, 1001), 2 => rng.Next(-1_000_000_000, 1_000_000_001), _ => BigInteger.Pow(10, rng.Next(0, 28)) * rng.Next(-9, 10) };
    var (al, ah) = Sorted(Bound(), Bound());
    var (bl, bh) = Sorted(Bound(), Bound());
    var a = InBox(al, ah);
    var b = InBox(bl, bh);
    if (a is null || b is null) return;
    void Check(string op, Func<decimal, decimal, decimal> f, BigInteger lo, BigInteger hi)
    {
        decimal r;
        try { r = f(a.Value, b.Value); } catch (OverflowException) { return; } catch (DivideByZeroException) { return; }
        Count($"bounds of a {op} b");
        if (ToBig(decimal.Floor(r)) < lo || ToBig(decimal.Ceiling(r)) > hi) Violation($"a {op} b leaves its bounds [{lo}, {hi}]: {a} {b} -> {r}");
    }
    Check("+", (x, y) => x + y, al + bl, ah + bh);
    Check("-", (x, y) => x - y, al - bh, ah - bl);
    var products = new[] { al * bl, al * bh, ah * bl, ah * bh };
    Check("*", (x, y) => x * y, products.Min(), products.Max());
    if (bl.Sign > 0 || bh.Sign < 0)
    {
        var corners = new[] { (al, bl), (al, bh), (ah, bl), (ah, bh) };
        Check("/", (x, y) => x / y, corners.Select(c => FloorDiv(c.Item1, c.Item2)).Min(), corners.Select(c => -FloorDiv(-c.Item1, c.Item2)).Max());
    }
}

(BigInteger, BigInteger) Sorted(BigInteger x, BigInteger y) => x <= y ? (x, y) : (y, x);

// A decimal in [lo, hi]: an end, or a random value in between with a random number of places.
decimal? InBox(BigInteger lo, BigInteger hi)
{
    try
    {
        var l = (decimal)lo;
        var h = (decimal)hi;
        return rng.Next(4) switch
        {
            0 => l,
            1 => h,
            _ => Math.Clamp(l + (h - l) * (decimal)rng.NextDouble(), l, h),
        };
    }
    catch (OverflowException) { return null; }
}

static BigInteger FloorDiv(BigInteger a, BigInteger b)
{
    var q = BigInteger.DivRem(a, b, out var rem);
    return !rem.IsZero && (rem.Sign < 0) != (b.Sign < 0) ? q - 1 : q;
}

// #228: for two multiples of 10^-s, x <= y is x < y + 10^-s.
void CheckGridComparison()
{
    var s = rng.Next(0, 29);
    var x = decimal.Round(RandomDecimal(), s);
    var y = rng.Next(3) == 0 ? x : decimal.Round(rng.Next(2) == 0 ? RandomDecimal() : Near(x), s);
    var (xn, xs) = Units(x);
    var (yn, ys) = Units(y);
    // y + 10^-s, exactly: (yn * 10^(s - ys) + 1) / 10^s, compared with x = xn * 10^(s - xs) / 10^s.
    var xu = xn * BigInteger.Pow(10, s - xs);
    var yu = yn * BigInteger.Pow(10, s - ys);
    if ((x <= y) != (xu < yu + 1) || (x < y) != (xu + 1 <= yu)) Violation($"grid comparison: {x} {y} at scale {s}");
    Count("grid comparison");
}

void CheckPoint(string name, decimal a, decimal b, (BigInteger Num, BigInteger Den) exact, decimal result, decimal point)
{
    var (pn, ps) = Units(point);
    var pd = BigInteger.Pow(10, ps);
    var cmpExact = (exact.Num * pd).CompareTo(pn * exact.Den);
    var cmpResult = result.CompareTo(point);
    if ((cmpExact <= 0 && cmpResult > 0) || (cmpExact >= 0 && cmpResult < 0))
        Violation($"{name} crosses {point}: {a} {b} -> {result}");
}

void CheckIntegerBounds(string name, (BigInteger Num, BigInteger Den) exact, decimal result)
{
    var floor = BigInteger.DivRem(exact.Num, exact.Den, out var rem);
    if (rem.Sign < 0) floor -= 1;
    var ceiling = rem.IsZero ? floor : floor + 1;
    if (ToBig(decimal.Floor(result)) < floor || ToBig(decimal.Ceiling(result)) > ceiling)
        Violation($"{name} leaves [floor, ceiling] of the exact value: {result}");
}

// Spec.Sum over decimal: a loop of +, and past an overflow the exact partial sum, rounded as + rounds when back in range.
void CheckSpecSum()
{
    var n = rng.Next(0, 12);
    var terms = Enumerable.Range(0, n).Select(_ => rng.Next(4) == 0 ? (rng.Next(2) == 0 ? 1 : -1) * decimal.MaxValue / rng.Next(1, 3) : RandomDecimal()).ToArray();
    decimal? actual;
    try { actual = Spec.Sum(0, n, k => terms[k]); } catch (OverflowException) { actual = null; }
    decimal? loop = 0m;
    try { foreach (var t in terms) loop += t; } catch (OverflowException) { loop = null; }
    if (loop is not null && actual != loop) Violation($"Spec.Sum differs from the loop: {string.Join(", ", terms)}");
    // The model's fold: rho on each step that is in range, the exact value on a step that is not.
    var (num, den) = (BigInteger.Zero, BigInteger.One);
    var inRange = true;
    foreach (var t in terms)
    {
        var (tn, ts) = Units(t);
        var td = BigInteger.Pow(10, ts);
        (num, den) = (num * td + tn * den, den * td);
        if (Rho(num, den) is { } r) { (num, den) = ToRational(r); inRange = true; } else inRange = false;
    }
    var model = inRange ? Rho(num, den) : null;
    if (model != actual) Violation($"Spec.Sum differs from the model's fold: {string.Join(", ", terms)} -> {actual?.ToString() ?? "overflow"}, model {model?.ToString() ?? "overflow"}");
    Count("Spec.Sum");
    if (loop is null) Count("Spec.Sum with an overflowing partial sum");
}

// A decimal next to the result: one unit of its last digit away, or the result truncated, or an integer near it.
decimal Near(decimal r)
{
    try
    {
        var (u, s) = Units(r);
        return rng.Next(4) switch
        {
            0 => r + new decimal(1, 0, 0, rng.Next(2) == 0, (byte)s),
            1 => decimal.Truncate(r),
            2 => decimal.Round(r, rng.Next(0, 29)),
            _ => decimal.Truncate(r) + rng.Next(-2, 3),
        };
    }
    catch (OverflowException) { return 0m; }
}

// ---- reference arithmetic ---------------------------------------------------------------------------------------

// The decimal .NET should return for num / den: the largest scale t <= 28 at which the value, rounded half to even,
// has a coefficient below 2^96; null when none (OverflowException).
decimal? Rho(BigInteger num, BigInteger den)
{
    var negative = num.Sign < 0;
    var magnitude = BigInteger.Abs(num);
    for (var t = 28; t >= 0; t--)
    {
        var q = BigInteger.DivRem(magnitude * BigInteger.Pow(10, t), den, out var rem);
        var twice = rem * 2;
        if (twice > den || (twice == den && !q.IsEven)) q += 1;
        if (q < two96)
        {
            return new decimal((int)(uint)(q & uint.MaxValue), (int)(uint)((q >> 32) & uint.MaxValue), (int)(uint)(q >> 64), negative && !q.IsZero, (byte)t);
        }
    }
    return null;
}

static (BigInteger Units, int Scale) Units(decimal value)
{
    var bits = decimal.GetBits(value);
    var units = new BigInteger((uint)bits[0]) | (new BigInteger((uint)bits[1]) << 32) | (new BigInteger((uint)bits[2]) << 64);
    return (bits[3] < 0 ? -units : units, (bits[3] >> 16) & 0xFF);
}

static (BigInteger, BigInteger) ToRational(decimal value)
{
    var (u, s) = Units(value);
    return (u, BigInteger.Pow(10, s));
}

static bool SameValue(decimal value, BigInteger num, BigInteger den)
{
    var (u, s) = Units(value);
    return u * den == num * BigInteger.Pow(10, s);
}

static BigInteger ToBig(decimal integral) => Units(integral) is var (u, s) ? u / BigInteger.Pow(10, s) : 0;

static BigInteger CeilAbs(decimal value) => ToBig(decimal.Ceiling(Math.Abs(value)));

decimal WithTrailingZeros(decimal value)
{
    var (u, s) = Units(value);
    var extra = rng.Next(0, 29 - s);
    while (extra > 0 && BigInteger.Abs(u) * BigInteger.Pow(10, extra) >= two96) extra--;
    var m = BigInteger.Abs(u) * BigInteger.Pow(10, extra);
    return new decimal((int)(uint)(m & uint.MaxValue), (int)(uint)((m >> 32) & uint.MaxValue), (int)(uint)(m >> 64), u.Sign < 0, (byte)(s + extra));
}

// Scales 0-28, coefficients of every size up to 96 bits, and a few special shapes (ties, near MaxValue, tiny values).
decimal RandomDecimal()
{
    switch (rng.Next(10))
    {
        case 0: return new decimal(rng.Next(0, 10)) / 10m * (rng.Next(2) == 0 ? 1 : -1);
        case 1: return (rng.Next(2) == 0 ? 1 : -1) * (decimal.MaxValue - rng.Next(0, 1000));
        case 2: return new decimal(1, 0, 0, rng.Next(2) == 0, (byte)rng.Next(20, 29)) * rng.Next(1, 100);
        case 3: return Math.Round((decimal)rng.Next(-1_000_000, 1_000_000) + (decimal)rng.Next(0, 100) / 100m, 2) * (rng.Next(3) == 0 ? 1_000_000_000_000m : 1m);
        case 4: return new decimal(rng.Next(), rng.Next(), rng.Next(), rng.Next(2) == 0, (byte)rng.Next(0, 29));
        case 5:
        {
            // x.5 at the last kept digit: 79228162514264337593543950335 / 10^k + 5 / 10^(k+1)
            var k = rng.Next(0, 28);
            var big = new decimal(-1, -1, -1, false, (byte)k);
            return big - new decimal(rng.Next(0, 10), 0, 0, false, (byte)k);
        }
        default:
        {
            var bits = rng.Next(0, 97);
            var m = BigInteger.Zero;
            for (var i = 0; i < bits; i++) m = (m << 1) | rng.Next(2);
            var scale = rng.Next(0, 29);
            return new decimal((int)(uint)(m & uint.MaxValue), (int)(uint)((m >> 32) & uint.MaxValue), (int)(uint)(m >> 64), rng.Next(2) == 0, (byte)scale);
        }
    }
}
