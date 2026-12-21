using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issues #127 and #143: <c>double</c>, <c>float</c> and <c>decimal</c> were exact SMT reals, so the prover proved
/// <c>x == x</c> for a double (false for NaN), <c>0.1 + 0.2 == 0.3</c>, <c>16777216f + 1f &gt; 16777216f</c> and
/// <c>1e-20m * 1e-20m &gt; 0m</c>. double and float are now IEEE binary64/binary32 (Z3 floating point, rounding to
/// nearest-even), and decimal <c>*</c> and <c>/</c> round, and since #163 <c>+</c> and <c>-</c> too.
/// </summary>
public class FloatingPointModelTests
{
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string methods) =>
        await AnalyzerTestHarness.AnalyzeAsync(
            "using System;\nusing System.Collections.Immutable;\nusing Verifiable.Contracts;\n" + $$"""
            public sealed record Reading(double Value);
            public struct Sample { public double Value; }
            public sealed record Holder(Sample S);

            [Verifiable]
            public static class F
            {
                {{methods}}
            }
            """,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static async Task AssertProvedAsync(string methods) => AssertNoErrors(await AnalyzeAsync(methods));

    private static void AssertNoErrors(ImmutableArray<Diagnostic> diags)
    {
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error && d.Id != "AD0001"),
            string.Join("\n", diags.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    /// <param name="allowUndecided">
    /// Accept VER103 (undecided) as well as VER102: either way the false claim is not proved. Only for queries Z3 is
    /// known to need seconds for (a division by a variable is a large bit-level circuit), which a loaded CI machine
    /// can push past the timeout.
    /// </param>
    private static async Task AssertRefutedAsync(string methods, string message, bool allowUndecided = false)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "AD0001" || (d.Id == "VER103" && !allowUndecided));
        Assert.True(diags.Any(d => (d.Id == "VER102" || (allowUndecided && d.Id == "VER103")) && d.GetMessage().Contains(message, System.StringComparison.Ordinal)),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertUnsupportedAsync(string methods, string message)
    {
        var diags = await AnalyzeAsync(methods);
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage().Contains(message, System.StringComparison.Ordinal)),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    [Fact]
    public async Task NaN_IsNotEqualToItself_AndBreaksTrichotomy()
    {
        await AssertRefutedAsync("""
            public static bool Self(double x) { Spec.Ensures<bool>(r => r, "reflexive"); return x == x; }
            """, "reflexive");
        await AssertRefutedAsync("""
            public static bool Split(double x) { Spec.Ensures<bool>(r => r, "trichotomy"); return x < 0 || x >= 0; }
            """, "trichotomy");
        await AssertProvedAsync("""
            public static bool Self(double x) { Spec.Ensures<bool>(r => r == !double.IsNaN(x), "only NaN"); return x == x; }
            public static bool Split(double x) { Spec.Requires(!double.IsNaN(x), "a number"); Spec.Ensures<bool>(r => r, "ok"); return x < 0 || x >= 0; }
            public static bool Ordered(double x, double y) { Spec.Requires(x < y, "ordered"); Spec.Ensures<bool>(r => r, "neither is NaN"); return !double.IsNaN(x) && !double.IsNaN(y); }
            """);
    }

    [Fact]
    public async Task DoubleArithmetic_RoundsEachOperation()
    {
        await AssertRefutedAsync("""
            public static bool Sum(double a, double b) { Spec.Requires(a == 0.1 && b == 0.2, "p"); Spec.Ensures<bool>(r => r, "exact"); return a + b == 0.3; }
            """, "exact");
        await AssertRefutedAsync("""
            public static bool Constant() { Spec.Ensures<bool>(r => r, "exact"); return 0.1 + 0.2 == 0.3; }
            """, "exact");
        await AssertProvedAsync("""
            public static bool Sum(double a, double b) { Spec.Requires(a == 0.1 && b == 0.2, "p"); Spec.Ensures<bool>(r => r, "as C# computes it"); return a + b == 0.30000000000000004; }
            public static double Half(double x) { Spec.Requires(x >= 1.0 && x <= 1000.0, "p"); Spec.Ensures<double>(r => r * 2.0 == x, "halving is exact"); return x / 2.0; }
            """);
    }

    [Fact]
    public async Task FloatArithmetic_RoundsToFloatEachStep()
    {
        await AssertRefutedAsync("""
            public static float Next(float f) { Spec.Requires(f >= 0f && f <= 100000000f, "p"); Spec.Ensures<float>(r => r > f, "grows"); return f + 1f; }
            """, "grows");
        await AssertRefutedAsync("""
            public static bool Constant() { Spec.Ensures<bool>(r => r, "grows"); return (16777216f + 1f) > 16777216f; }
            """, "grows");
        await AssertProvedAsync("""
            public static float Next(float f) { Spec.Requires(f >= 0f && f <= 1000000f, "below 2^24"); Spec.Ensures<float>(r => r > f, "grows"); return f + 1f; }
            """);
    }

    [Fact]
    public async Task DivisionByZero_DoesNotThrow_AndSignedZeroMatters()
    {
        await AssertProvedAsync("""
            public static double Inverse(double x) { Spec.Ensures<double>(r => x != 0.0 || double.IsInfinity(r) || double.IsNaN(r), "no throw"); return 1.0 / x; }
            public static bool Zeros(double x) { Spec.Requires(x == 0.0, "p"); Spec.Ensures<bool>(r => r, "-0.0 == 0.0"); return x == -0.0; }
            """);
        await AssertRefutedAsync("""
            public static double Inverse(double x) { Spec.Requires(x == 0.0, "p"); Spec.Ensures<double>(r => r > 0.0, "positive"); return 1.0 / x; }
            """, "positive", allowUndecided: true); // 1.0 / -0.0 is -infinity; the division circuit timed out once on macOS CI
    }

    [Fact]
    public async Task EqualsAndCompareTo_TreatNaNAsEqual()
    {
        await AssertProvedAsync("""
            public static bool Same(double x) { Spec.Ensures<bool>(r => r, "Equals is reflexive"); return x.Equals(x); }
            public static bool Zero(double x) { Spec.Requires(x == 0.0, "p"); Spec.Ensures<bool>(r => r, "zeros are Equal"); return x.Equals(0.0); }
            public static int Compare(double x) { Spec.Ensures<int>(r => r == 0, "itself"); return x.CompareTo(x); }
            public static int NaNFirst(double x) { Spec.Requires(!double.IsNaN(x), "p"); Spec.Ensures<int>(r => r == -1, "NaN is below"); return double.NaN.CompareTo(x); }
            public static bool RecordEquals(double x) { Spec.Ensures<bool>(r => r, "record Equals uses double.Equals"); return new Reading(x) == new Reading(x); }
            """);
        await AssertUnsupportedAsync("""
            public static bool Boxed(double x, object o) { return x.Equals(o); }
            """, "compares a Double with an object");
    }

    [Fact]
    public async Task StructWithDouble_Equality_AndDoubleKeys_AreRefused()
    {
        await AssertUnsupportedAsync("""
            public static bool Same(Sample a, Sample b) { return new Holder(a) == new Holder(b); }
            """, "struct holding a double or float");
        await AssertUnsupportedAsync("""
            public static bool Has(ImmutableDictionary<double, int> d) { return d.ContainsKey(-0.0); }
            """, "holds a double or float, and .NET finds 0.0 under -0.0");
    }

    [Fact]
    public async Task MathFunctions_FollowIeee()
    {
        await AssertRefutedAsync("""
            public static double Size(double x) { Spec.Ensures<double>(r => r >= 0.0, "not negative"); return Math.Abs(x); }
            """, "not negative");
        await AssertRefutedAsync("""
            public static double Biggest(double a, double b) { Spec.Ensures<double>(r => r >= a, "at least a"); return Math.Max(a, b); }
            """, "at least a");
        // The inputs are pinned so the refutation is cheap: over a whole range (x in [0, 100]) Z3 must search square
        // roots bit by bit. sqrt(2.0) * sqrt(2.0) is 2.0000000000000004. Even pinned, a loaded macOS runner timed out
        // (VER103), so an undecided answer is allowed; it is never a proof, and the claim is still never proved.
        await AssertRefutedAsync("""
            public static double Root(double x) { Spec.Requires(x == 2.0 || x == 3.0, "p"); Spec.Ensures<double>(r => r * r == x, "square"); return Math.Sqrt(x); }
            """, "square", allowUndecided: true);
        await AssertProvedAsync("""
            public static double Root(double x) { Spec.Requires(x >= 0.0, "p"); Spec.Ensures<double>(r => r >= 0.0, "not negative"); return Math.Sqrt(x); }
            public static double Biggest(double a, double b) { Spec.Requires(!double.IsNaN(a) && !double.IsNaN(b), "p"); Spec.Ensures<double>(r => r >= a && r >= b, "max"); return Math.Max(a, b); }
            public static double MinZero() { Spec.Ensures<double>(r => double.IsNegative(r), "-0.0 is below 0.0"); return Math.Min(0.0, -0.0); }
            public static double Floor(double x) { Spec.Requires(x >= 0.0 && x < 1.0, "p"); Spec.Ensures<double>(r => r == 0.0, "floor"); return Math.Floor(x); }
            public static double Round() { Spec.Ensures<double>(r => r == 2.0, "to even"); return Math.Round(2.5); }
            public static int Sign(double x) { Spec.Requires(!double.IsNaN(x), "p"); Spec.Ensures<int>(r => r >= -1 && r <= 1, "sign"); return Math.Sign(x); }
            public static double Clamp(double x) { Spec.Requires(!double.IsNaN(x), "p"); Spec.Ensures<double>(r => r >= 0.0 && r <= 1.0, "clamped"); return Math.Clamp(x, 0.0, 1.0); }
            public static double Rem(double x) { Spec.Requires(x >= 0.0 && x <= 1000.0, "p"); Spec.Ensures<double>(r => r >= 0.0 && r < 3.0, "fmod"); return x % 3.0; }
            """);
    }

    // #381: double.Clamp and float.Clamp are not Math.Clamp. .NET 8 and 9 run Math.Clamp's code; .NET 10 and later return NaN
    // when a bound is NaN and order -0.0 below +0.0. The model must hold for every runtime, so it states only what is true
    // of both.
    [Fact]
    public async Task GenericClamp_NaNBound_IsNotProvedNeverNaN()
    {
        await AssertRefutedAsync("""
            public static bool M() { Spec.Ensures<bool>(r => !r, "the clamp is never NaN"); return double.IsNaN(double.Clamp(double.MinValue, 4503599627370496.5, double.NaN)); }
            """, "the clamp is never NaN");
        await AssertRefutedAsync("""
            public static bool M(double x) { Spec.Requires(!double.IsNaN(x), "p"); Spec.Ensures<bool>(r => !r, "any x is clamped"); return double.IsNaN(double.Clamp(x, 1.0, double.NaN)); }
            """, "any x is clamped");
        await AssertRefutedAsync("""
            public static bool M() { Spec.Ensures<bool>(r => !r, "the clamp is never NaN"); return float.IsNaN(float.Clamp(float.MaxValue, float.Epsilon, float.NaN)); }
            """, "the clamp is never NaN");
        await AssertRefutedAsync("""
            public static bool M(float x) { Spec.Requires(!float.IsNaN(x), "p"); Spec.Ensures<bool>(r => !r, "a NaN low bound"); return float.IsNaN(float.Clamp(x, float.NaN, float.NegativeInfinity)); }
            """, "a NaN low bound");
    }

    [Fact]
    public async Task GenericClamp_SignedZero_IsNotProvedEitherWay()
    {
        // .NET 8 and 9 return -0.0 here, .NET 10 and later +0.0.
        await AssertRefutedAsync("""
            public static bool M() { Spec.Ensures<bool>(r => r, "positive zero"); return !double.IsNegative(double.Clamp(-0.0, 0.0, 0.0)); }
            """, "positive zero");
        await AssertRefutedAsync("""
            public static bool M() { Spec.Ensures<bool>(r => r, "negative zero"); return double.IsNegative(double.Clamp(-0.0, 0.0, 0.0)); }
            """, "negative zero");
    }

    [Fact]
    public async Task GenericClamp_FactsTrueOnEveryRuntime_StayProved()
    {
        await AssertProvedAsync("""
            public static double D(double x) { Spec.Requires(!double.IsNaN(x), "p"); Spec.Ensures<double>(r => r >= 0.0 && r <= 1.0, "bounded"); return double.Clamp(x, 0.0, 1.0); }
            public static float Fl(float x) { Spec.Requires(!float.IsNaN(x), "p"); Spec.Ensures<float>(r => r >= 0f && r <= 1f, "bounded"); return float.Clamp(x, 0f, 1f); }
            public static double Inside() { Spec.Ensures<double>(r => r == 3.0, "inside"); return double.Clamp(3.0, 1.0, 5.0); }
            public static double Zero() { Spec.Ensures<double>(r => r == 0.0, "zero is zero"); return double.Clamp(-0.0, 0.0, 0.0); }
            public static bool Math_() { Spec.Ensures<bool>(r => !r, "Math.Clamp skips a NaN bound"); return double.IsNaN(Math.Clamp(5.0, 1.0, double.NaN)); }
            public static bool MathF_() { Spec.Ensures<bool>(r => !r, "Math.Clamp skips a NaN bound"); return float.IsNaN(Math.Clamp(5f, float.NaN, 9f)); }
            """);
        await AssertRefutedAsync("""
            public static double M() { Spec.Ensures<double>(r => r == 1.0, "inverted"); return double.Clamp(3.0, 1.0, 0.5); }
            """, "requires min <= max");
    }

    private static bool SameDouble(double a, double b) =>
        double.IsNaN(a) ? double.IsNaN(b) : System.BitConverter.DoubleToInt64Bits(a) == System.BitConverter.DoubleToInt64Bits(b);

    private static bool SameSingle(float a, float b) =>
        float.IsNaN(a) ? float.IsNaN(b) : System.BitConverter.SingleToInt32Bits(a) == System.BitConverter.SingleToInt32Bits(b);

    [Fact]
    public void GenericClamp_OnThisRuntime_IsOneOfTheTwoModelledResults()
    {
        double[] values = [double.NaN, double.NegativeInfinity, -1.0, -0.0, 0.0, 2.5, double.PositiveInfinity];
        foreach (var x in values)
        {
            foreach (var lo in values)
            {
                foreach (var hi in values.Where(h => !(lo > h))) // both throw ArgumentException when lo > hi
                {
                    var mathClamp = Math.Clamp(x, lo, hi);
                    var propagating = Math.Min(Math.Max(x, lo), hi); // IEEE minimum and maximum: NaN wins, -0.0 below +0.0
                    var actual = double.Clamp(x, lo, hi);
                    Assert.True(
                        SameDouble(actual, mathClamp) || SameDouble(actual, propagating),
                        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"double.Clamp({x}, {lo}, {hi}) = {actual}; Math.Clamp = {mathClamp}; propagating = {propagating}"));
                    var f = float.Clamp((float)x, (float)lo, (float)hi);
                    var fMath = Math.Clamp((float)x, (float)lo, (float)hi);
                    var fProp = MathF.Min(MathF.Max((float)x, (float)lo), (float)hi);
                    Assert.True(
                        SameSingle(f, fMath) || SameSingle(f, fProp),
                        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"float.Clamp({x}, {lo}, {hi}) = {f}; Math.Clamp = {fMath}; propagating = {fProp}"));
                }
            }
        }
    }

    // Pins today's precision loss (#381): every call of double.Clamp gets its own value, so two calls with the same arguments
    // are not known to agree, though they do on every runtime. Math.Clamp is exact and keeps the proof.
    [Fact]
    public async Task GenericClamp_TwoCallsWithTheSameArguments_AreNotKnownToAgree()
    {
        // A NaN bound is allowed here (it does not throw): there the two values may differ, so nothing is known.
        await AssertRefutedAsync("""
            public static double M(double x, double lo, double hi)
            {
                Spec.Requires(!(lo > hi), "p");
                Spec.Ensures<double>(r => double.IsNaN(r) == double.IsNaN(double.Clamp(x, lo, hi)), "the same clamp");
                return double.Clamp(x, lo, hi);
            }
            """, "the same clamp");
        await AssertRefutedAsync("""
            public static bool M(double x, double lo, double hi)
            {
                Spec.Requires(!(lo > hi), "p");
                Spec.Ensures<bool>(r => r, "two locals");
                var a = double.Clamp(x, lo, hi);
                var b = double.Clamp(x, lo, hi);
                return double.IsNaN(a) == double.IsNaN(b);
            }
            """, "two locals");
        // The workarounds: use one value, or Math.Clamp, whose model is exact.
        await AssertProvedAsync("""
            public static bool One(double x, double lo, double hi)
            {
                Spec.Requires(!(lo > hi), "p");
                Spec.Ensures<bool>(r => r, "one value");
                var a = double.Clamp(x, lo, hi);
                return double.IsNaN(a) == double.IsNaN(a);
            }

            public static double M(double x, double lo, double hi)
            {
                Spec.Requires(!(lo > hi), "p");
                Spec.Ensures<double>(r => double.IsNaN(r) == double.IsNaN(Math.Clamp(x, lo, hi)), "the same clamp");
                return Math.Clamp(x, lo, hi);
            }
            """);
    }

    // With no NaN bound (lo <= hi is false for a NaN) the two modelled results of double.Clamp are the same number, so two calls
    // with the same arguments agree up to the sign of a zero. This is what keeps the precision loss of #381 from reaching real code.
    [Fact]
    public async Task GenericClamp_TwoCallsWithTheSameArguments_AgreeWhenNoBoundIsNaN()
    {
        await AssertProvedAsync("""
            public static bool M(double x, double lo, double hi)
            {
                Spec.Requires(lo <= hi, "no NaN bound, and ordered");
                Spec.Ensures<bool>(r => r, "the two calls agree");
                var a = double.Clamp(x, lo, hi);
                var b = double.Clamp(x, lo, hi);
                return a == b || (double.IsNaN(a) && double.IsNaN(b));
            }
            """);
    }

    // double.Clamp has two results (#381), which a quantifier cannot hold as one fresh value per call: it is refused there.
    [Fact]
    public async Task GenericClamp_InsideAQuantifier_IsRefused()
    {
        await AssertUnsupportedAsync("""
            public static bool M(double lo, double hi)
            {
                Spec.Requires(lo <= hi, "ordered");
                Spec.Ensures<bool>(r => r, "every clamp is a number");
                return Spec.ForAll(0, 3, i => !double.IsNaN(double.Clamp(i, lo, hi)));
            }
            """, "'double.Clamp(i, lo, hi)' returns a different result on .NET 8/9 and .NET 10 and later");
        // Math.Clamp is exact on every runtime, so it stays allowed there.
        await AssertProvedAsync("""
            public static bool M(double lo, double hi)
            {
                Spec.Requires(lo <= hi, "ordered");
                Spec.Ensures<bool>(r => r, "every clamp is a number");
                return Spec.ForAll(0, 3, i => !double.IsNaN(Math.Clamp((double)i, lo, hi)));
            }
            """);
    }

    private static async Task AssertNoErrorsInSourceAsync(string source) =>
        AssertNoErrors(await AnalyzerTestHarness.AnalyzeAsync(
            "using System;\nusing Verifiable.Contracts;\n" + source,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false));

    // The fact of double.Clamp is a definition, not a contract fact, so it may be recorded where a rule is read at entry.
    [Fact]
    public async Task GenericClamp_InARequires_IsLowered()
    {
        await AssertNoErrorsInSourceAsync("""
            [Verifiable]
            public static class G
            {
                public static bool M(double x, double lo, double hi)
                {
                    Spec.Requires(lo <= hi && !double.IsNaN(double.Clamp(x, lo, hi)), "the clamp is a number");
                    Spec.Ensures<bool>(r => r || !r, "total");
                    return x < lo;
                }

                public static float Mf(float x, float lo, float hi)
                {
                    Spec.Requires(lo <= hi && !float.IsNaN(float.Clamp(x, lo, hi)), "the clamp is a number");
                    return x;
                }
            }
            """);
    }

    [Fact]
    public async Task GenericClamp_InAnInvariant_IsLowered()
    {
        await AssertNoErrorsInSourceAsync("""
            [Verifiable]
            public sealed record Window(double X, double Lo, double Hi)
            {
                [Invariant("The clamp is a number.")]
                public bool Ok => Lo <= Hi && !double.IsNaN(double.Clamp(X, Lo, Hi));

                public bool Use() { Spec.Ensures<bool>(r => r || !r, "total"); return X < Lo; }
            }
            """);
    }

    [Fact]
    public async Task GenericClamp_InATypeAliasRule_IsLowered()
    {
        await AssertNoErrorsInSourceAsync("""
            [TypeAlias<double>("A ratio whose clamp is a number.")]
            public readonly partial record struct Ratio
            {
                public static bool IsValid(double value) => !double.IsNaN(double.Clamp(value, 0.0, 1.0));
            }

            [Verifiable]
            public static class G
            {
                public static double M(Ratio r) { Spec.Ensures<double>(x => x == x || x != x, "total"); return r.Value; }
            }
            """);
    }

    [Fact]
    public async Task Conversions_RoundTruncateAndCheck()
    {
        await AssertRefutedAsync("""
            public static int ToInt(double d) { Spec.Requires(!(d >= 100.0) && !(d <= -100.0), "p"); return checked((int)d); }
            """, "NaN and the infinities throw too");
        // 64-bit conversions to and from double are large circuits for Z3: under load this may be a timeout (VER103), which
        // rejects the method too.
        var roundTrip = await AnalyzeAsync("""
            public static long RoundTrip(long n) { Spec.Requires(n > 0 && n < 1000000000000000000, "p"); Spec.Ensures<long>(r => r == n, "same"); return checked((long)(double)n); }
            """);
        Assert.Contains(roundTrip, d => d.Id is "VER102" or "VER103");
        // The range check of the checked float-to-int conversion is a large circuit; a loaded macOS runner timed out on it
        // (VER103). Undecided is never a proof, and "same" must still be refuted or undecided, never proved.
        await AssertRefutedAsync("""
            public static int Back(int n) { Spec.Requires(n >= 0 && n <= 100000000, "p"); Spec.Ensures<int>(r => r == n, "same"); return checked((int)(float)n); }
            """, "same", allowUndecided: true);
        await AssertRefutedAsync("""
            public static float Narrow(double d) { Spec.Requires(d == 0.1, "p"); Spec.Ensures<float>(r => r == d, "same"); return (float)d; }
            """, "same");
        await AssertProvedAsync("""
            public static int Back(int n) { Spec.Ensures<int>(r => r == n, "an int fits a double"); return checked((int)(double)n); }
            public static int Whole(double d) { Spec.Requires(d > -1.0 && d < 1.0, "p"); Spec.Ensures<int>(r => r == 0, "truncated"); return (int)d; }
            public static uint Small(double d) { Spec.Requires(d > -1.0 && d < 1.0, "p"); Spec.Ensures<uint>(r => r == 0, "truncated"); return checked((uint)d); }
            public static double Widen(float f) { Spec.Ensures<double>(r => r == f || float.IsNaN(f), "exact"); return f; }
            public static decimal ToMoney(double d) { Spec.Requires(d >= 0.0 && d <= 1000000.0, "p"); Spec.Ensures<decimal>(r => r >= 0m, "sign kept"); return (decimal)d; }
            """);
    }

    [Fact]
    public async Task DecimalMultiplyAndDivide_Round()
    {
        await AssertRefutedAsync("""
            public static decimal Product(decimal a, decimal b) { Spec.Requires(a > 0m && a < 1m && b > 0m && b < 1m, "p"); Spec.Ensures<decimal>(r => r > 0m, "positive"); return a * b; }
            """, "positive");
        await AssertRefutedAsync("""
            public static decimal Third(decimal x) { Spec.Requires(x == 1m, "p"); Spec.Ensures<decimal>(r => r * 3m == 1m, "exact"); return x / 3m; }
            """, "exact");
        await AssertRefutedAsync("""
            public static bool Constant() { Spec.Ensures<bool>(r => r, "positive"); return 0.00000000000000000001m * 0.00000000000000000001m > 0m; }
            """, "positive");
        await AssertProvedAsync("""
            public static decimal Line(decimal price, int quantity) { Spec.Requires(price >= 0m && price <= 1000000m && quantity >= 1 && quantity <= 1000, "p"); Spec.Ensures<decimal>(r => r >= price && r >= 0m, "at least one unit"); return price * quantity; }
            public static decimal Same(decimal price, int quantity) { Spec.Requires(price >= 0m && price <= 1000000m && quantity >= 0 && quantity <= 1000, "p"); Spec.Ensures<decimal>(r => r == price * quantity, "the same rounding"); return price * quantity; }
            public static decimal Bigger(decimal price, int quantity) { Spec.Requires(price >= 0m && price <= 1000000m && quantity >= 0 && quantity <= 1000, "p"); Spec.Ensures<decimal>(r => r <= price * 1000, "monotone"); return price * quantity; }
            public static decimal Integers(int a) { Spec.Requires(a >= 0 && a <= 1000, "p"); Spec.Ensures<decimal>(r => r == a * 3, "an integer product is exact"); return (decimal)a * 3m; }
            public static decimal Halves(int a) { Spec.Requires(a >= 0 && a <= 1000, "p"); Spec.Ensures<decimal>(r => r * 2m == a, "a product that fits is exact"); return a * 0.5m; }
            public static decimal Quotient(decimal x) { Spec.Requires(x >= 0m && x <= 1000m, "p"); Spec.Ensures<decimal>(r => r >= 0m && r <= x, "between 0 and x"); return x / 3m; }
            """);
    }

    [Fact]
    public async Task DecimalAddAndSubtract_Round()
    {
        // #163: 10000000000m + 1e-28m needs 39 digits and rounds back to 10000000000m.
        await AssertRefutedAsync("""
            public static decimal Grow(decimal a, decimal b) { Spec.Requires(a >= 1m && a <= 1000000000000m && b > 0m && b <= 1m, "p"); Spec.Ensures<decimal>(r => r > a, "bigger"); return a + b; }
            """, "bigger");
        await AssertRefutedAsync("""
            public static bool Literals() { Spec.Ensures<bool>(r => r, "bigger"); var big = 10000000000m; var tiny = 0.0000000000000000000000000001m; return big + tiny > big; }
            """, "bigger");
        await AssertRefutedAsync("""
            public static bool Max() { Spec.Ensures<bool>(r => r, "smaller"); var max = 79228162514264337593543950335m; var d = 0.4m; return max - d < max; }
            """, "smaller");
        await AssertRefutedAsync("""
            public static decimal Back(decimal a, decimal b) { Spec.Requires(a >= 0m && a <= 1000000m && b >= 0m && b <= 1000000m, "p"); Spec.Ensures<decimal>(r => r - b == a, "undone"); return a + b; }
            """, "undone");
        await AssertProvedAsync("""
            public static decimal Monotone(decimal a, decimal b) { Spec.Requires(a >= 0m && a <= 1000000m && b >= 0m && b <= 1000000m, "p"); Spec.Ensures<decimal>(r => r >= a && r >= b && r <= 2000000m, "between"); return a + b; }
            public static decimal Difference(decimal a, decimal b) { Spec.Requires(a >= 0m && a <= 1000000m && b >= 0m && b <= a, "p"); Spec.Ensures<decimal>(r => r >= 0m && r <= a, "between"); return a - b; }
            public static decimal Same(decimal a, decimal b) { Spec.Requires(a >= 0m && a <= 1000000m && b >= 0m && b <= 1000000m, "p"); Spec.Ensures<decimal>(r => r == b + a, "the same rounding"); return a + b; }
            public static decimal Chain(decimal a, decimal b, decimal c) { Spec.Requires(a >= 0m && a <= 1000000m && b >= 0m && b <= 1000000m && c >= 0m && c <= 1000000m, "p"); Spec.Ensures<decimal>(r => r >= c && r <= 3000002m, "bounded"); var t = a + b; return t + c; }
            public static decimal Shifted(decimal a) { Spec.Requires(a >= 0m && a <= 1000000m, "p"); Spec.Ensures<decimal>(r => r <= 1000001m, "at most one more"); return a + 1m; }
            public static decimal Integers(int a, long b) { Spec.Ensures<decimal>(r => r - b == a, "integers add exactly"); return (decimal)a + b; }
            public static decimal Cents(int a) { Spec.Ensures<decimal>(r => r - 0.25m == a, "a sum that fits is exact"); return a + 0.25m; }
            public static decimal Money(decimal a, decimal b)
            {
                Spec.Requires(decimal.Round(a, 2) == a && decimal.Round(b, 2) == b && a >= -1000000000m && a <= 1000000000m && b >= -1000000000m && b <= 1000000000m, "two-place amounts");
                Spec.Ensures<decimal>(r => r - b == a && decimal.Round(r, 2) == r, "money adds exactly");
                return a + b;
            }
            """);
    }

    [Fact]
    public async Task DecimalSpecSum_AddsLikePlus()
    {
        await AssertProvedAsync("""
            public static decimal Two(ImmutableArray<decimal> ys) { Spec.Requires(!ys.IsDefault && ys.Length == 2 && ys[0] >= 0m && ys[0] <= 1000m && ys[1] >= 0m && ys[1] <= 1000m, "p"); Spec.Ensures<decimal>(r => r == ys[0] + ys[1], "a loop of +"); return Spec.Sum(0, 2, k => ys[k]); }
            public static decimal Longs(ImmutableArray<long> xs) { Spec.Requires(!xs.IsDefault && xs.Length == 2 && xs[0] >= -1000000000000000000 && xs[0] <= 1000000000000000000 && xs[1] >= -1000000000000000000 && xs[1] <= 1000000000000000000, "p"); Spec.Ensures<decimal>(r => r - xs[1] == xs[0], "long terms add exactly"); return Spec.Sum(0, 2, k => (decimal)xs[k]); }
            """);
        await AssertRefutedAsync("""
            public static decimal Undo(ImmutableArray<decimal> ys) { Spec.Requires(!ys.IsDefault && ys.Length == 2 && ys[0] >= 0m && ys[0] <= 1000m && ys[1] >= 0m && ys[1] <= 1000m, "p"); Spec.Ensures<decimal>(r => r - ys[1] == ys[0], "undone"); return Spec.Sum(0, 2, k => ys[k]); }
            """, "undone");
    }

    [Fact]
    public async Task OtherForms_NullablePatternsAndGenericStatics()
    {
        await AssertProvedAsync("""
            public static bool Lifted(double? d) { Spec.Ensures<bool>(r => !r || d.HasValue, "null is not above"); return d > 1.0; }
            public static bool LiftedNaN(double? d) { Spec.Requires(d.HasValue && double.IsNaN(d.Value), "p"); Spec.Ensures<bool>(r => !r, "NaN != NaN"); return d == d; }
            public static bool InRange(double x) { Spec.Ensures<bool>(r => !r || !double.IsNaN(x), "a NaN matches no relation"); return x is > 0.0 and < 1.0; }
            public static bool ZeroPattern(double x) { Spec.Requires(x == 0.0, "p"); Spec.Ensures<bool>(r => r, "-0.0 is 0.0"); return x is 0.0; }
            public static float Compound(float f) { Spec.Requires(f >= 0f && f <= 1000f, "p"); Spec.Ensures<float>(r => r >= f, "grows"); f += 1; f++; return f; }
            public static double Away() { Spec.Ensures<double>(r => r == 3.0, "away from zero"); return Math.Round(2.5, MidpointRounding.AwayFromZero); }
            public static double GenericMax(double a, double b) { Spec.Requires(!double.IsNaN(a) && !double.IsNaN(b), "p"); Spec.Ensures<double>(r => r >= a, "max"); return double.Max(a, b); }
            public static float RootF(float x) { Spec.Requires(x >= 0f, "p"); Spec.Ensures<float>(r => r >= 0f, "root"); return MathF.Sqrt(x); }
            public static double Negate(double x) { Spec.Requires(x > 0.0, "p"); Spec.Ensures<double>(r => r < 0.0, "negative"); return -x; }
            """);
    }

    [Fact]
    public void Literals_AreTheExactBits_AndModelValuesPrintAsCSharp()
    {
        Assert.Equal("(fp #b0 #b01111111011 #b1001100110011001100110011001100110011001100110011010)", SmtFloat.Literal(0.1));
        Assert.Equal("(_ NaN 11 53)", SmtFloat.Literal(double.NaN));
        Assert.Equal("(fp #b1 #b00000000000 #b0000000000000000000000000000000000000000000000000000)", SmtFloat.Literal(-0.0));
        Assert.Equal("(fp #b0 #b10010111 #b00000000000000000000000)", SmtFloat.Literal(16777216f));

        Assert.Equal("0.1", SmtFloat.TryFormatModelValue("(fp #b0 #b01111111011 #x999999999999a)"));
        Assert.Equal("NaN", SmtFloat.TryFormatModelValue("(_ NaN 11 53)"));
        Assert.Equal("-0", SmtFloat.TryFormatModelValue("(_ -zero 11 53)"));
        Assert.Equal("-Infinity", SmtFloat.TryFormatModelValue("(_ -oo 8 24)"));
        Assert.Equal("16777216f", SmtFloat.TryFormatModelValue("(fp #b0 #b10010111 #b00000000000000000000000)"));
        Assert.Null(SmtFloat.TryFormatModelValue("(/ 1 3)"));
    }
}
