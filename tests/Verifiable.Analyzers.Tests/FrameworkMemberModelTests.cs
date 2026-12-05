using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #131: framework (BCL) constructors and members the prover does not model are refused, in the gatekeeper
/// (VER006) and in the lowerer (VER101), instead of being taken for a default or fresh value.
/// </summary>
public class FrameworkMemberModelTests
{
    private static async Task<Diagnostic[]> Analyze(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();

    private static async Task<Diagnostic[]> AnalyzeSmtOnly(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static void AssertClean(Diagnostic[] diags) =>
        Assert.True(diags.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error), Show(diags));

    private static string Body(string usings, string body) => $$"""
        using System;
        {{usings}}
        using Verifiable.Contracts;
        namespace Sample;

        [Verifiable]
        public static class C
        {
            {{body}}
        }
        """;

    [Theory]
    [InlineData("public static int M(int n) { Spec.Requires(n >= 0); var s = new string('a', n); return 0; }", "new string(...)")]
    [InlineData("public static int M(string s) { Spec.Requires(s != null); var g = new Guid(s); return 0; }", "new Guid(...)")]
    [InlineData("public static decimal M(int n) => new decimal(n);", "new decimal(...)")]
    [InlineData("public static int M(int n) { var v = new Version(n, 0); return 0; }", "new Version(...)")]
    [InlineData("public static int M() { var o = new object(); return 0; }", "new object(...)")]
    [InlineData("public static DateOnly M() => new DateOnly(2000, 1, 1, new System.Globalization.GregorianCalendar());", "new DateOnly(...)")]
    public async Task UnmodelledFrameworkConstructor_IsRefusedByTheGatekeeper(string member, string shown)
    {
        var diags = await Analyze(Body("", member));
        Assert.True(diags.Any(d => d.Id == "VER006" && d.Severity == DiagnosticSeverity.Error && d.GetMessage().Contains(shown)), Show(diags));
    }

    [Theory]
    [InlineData("public static int M(int n) { Spec.Requires(n >= 0); var s = new string('a', n); return s.Length; }")]
    [InlineData("public static decimal M(int n) => new decimal(n);")]
    [InlineData("public static int M(string s) { Spec.Requires(s != null); var g = new Guid(s); return 0; }")]
    public async Task UnmodelledFrameworkConstructor_FailsClosedInTheLowerer(string member)
    {
        // Without the gatekeeper, the prover itself refuses the construction (fail closed), instead of a default value.
        var diags = await AnalyzeSmtOnly(Body("", member));
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage().Contains("framework constructor the prover does not model")), Show(diags));
    }

    [Fact]
    public async Task ModelledFrameworkConstructors_AreAccepted()
    {
        var diags = await Analyze(Body("using System.Collections.Generic; using System.Collections.Immutable;", """
            public static int Nullable(int n)
            {
                Spec.Ensures<int>(r => r == n);
                int? x = new int?(n);
                int? none = new int?();
                return none.HasValue ? 0 : x.Value;
            }

            public static int Tuple(int a, int b)
            {
                Spec.Requires(a >= -1000 && a <= 1000 && b >= -1000 && b <= 1000);
                Spec.Ensures<int>(r => r == a - b);
                var t = new ValueTuple<int, int>(a, b);
                return t.Item1 - t.Item2;
            }

            public static bool Zeroes()
            {
                Spec.Ensures<bool>(r => r);
                var d = new decimal();
                var a = new ImmutableArray<int>();
                var p = new KeyValuePair<int, int>(1, 2);
                return d == 0m && a.IsDefault;
            }

            public static bool Calendar(long ticks)
            {
                Spec.Requires(ticks >= 0 && ticks <= 1000);
                Spec.Ensures<bool>(r => r);
                return new DateTime(ticks) < new DateTime(2000, 1, 1) && new TimeSpan(1, 0, 0).Ticks > 0 &&
                       new DateOnly(2000, 1, 2) > new DateOnly(2000, 1, 1) && new TimeSpan(ticks).Ticks == ticks;
            }
            """));
        AssertClean(diags);
    }

    [Fact]
    public async Task NewNullable_HoldsItsValue()
    {
        // `new int?(n)` used to be lowered as null, so this false postcondition was proved.
        var diags = await Analyze(Body("", """
            public static bool Has(int n)
            {
                Spec.Ensures<bool>(r => r == false);
                int? x = new int?(n);
                return x.HasValue;
            }
            """));
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task ExceptionInThrow_IsLeftToTheThrowDiagnostic()
    {
        var diags = await Analyze(Body("", """
            public static int M(int n) => n > 0 ? n : throw new ArgumentOutOfRangeException(nameof(n));
            """));
        Assert.Contains(diags, d => d.Id == "VER005");
        Assert.DoesNotContain(diags, d => d.Id == "VER006" && d.GetMessage().Contains("ArgumentOutOfRangeException"));
    }

    [Theory]
    [InlineData("public static bool M(string s, int i) { Spec.Requires(s != null); return char.IsDigit(s, i); }")]
    [InlineData("public static double M(double x, int d) { Spec.Requires(d >= 0 && d <= 20); return Math.Round(x, d); }")]
    [InlineData("public static bool M(string s) { Spec.Requires(s != null); return char.IsLetter(s, 0); }")]
    public async Task UnmodelledFrameworkMember_FailsClosedInTheLowerer(string member)
    {
        // These overloads are trusted by name, but have no model: the call used to be a fresh value with no check that it
        // does not throw (an index outside the string, more than 15 digits).
        var diags = await AnalyzeSmtOnly(Body("", member));
        // Round(x, d) is modelled since #199 for a constant d in 0..15 (a gate), so a variable d says so instead.
        Assert.True(diags.Any(d => d.Id == "VER101" &&
            (d.GetMessage().Contains("framework member the prover does not model") || d.GetMessage().Contains("models only for certain arguments"))), Show(diags));
    }

    [Fact]
    public async Task CharPredicateOnAStringIndex_IsRefusedByTheGatekeeper()
    {
        var diags = await Analyze(Body("", "public static bool M(string s) { Spec.Requires(s != null && s.Length > 0); return char.IsDigit(s, 0); }"));
        Assert.True(diags.Any(d => d.Id == "VER006" && d.GetMessage().Contains("Char.IsDigit")), Show(diags));
    }

    [Fact]
    public async Task TotalUnmodelledAndModelledMembers_AreAccepted()
    {
        var diags = await Analyze(Body("", """
            public static bool Digit(char c)
            {
                Spec.Ensures<bool>(r => r || !r);
                return char.IsDigit(c) || char.IsLetter(c) || char.IsWhiteSpace(c);
            }

            public static decimal Arith(decimal a, decimal b)
            {
                // Two decimal places each, so a + b fits without rounding (#163): with more digits .NET can round.
                Spec.Requires(a >= -1000m && a <= 1000m && b >= 1m && b <= 1000m);
                Spec.Requires(decimal.Round(a, 2) == a && decimal.Round(b, 2) == b);
                Spec.Ensures<decimal>(r => r == a);
                return decimal.Subtract(decimal.Add(a, b), b);
            }

            public static int Quotient(int a, int b)
            {
                Spec.Requires(a >= 0 && a <= 1000 && b >= 1 && b <= 10);
                Spec.Ensures<int>(r => r == a / b);
                var rem = 0;
                return Math.DivRem(a, b, out rem);
            }
            """));
        AssertClean(diags);
    }

    [Fact]
    public async Task DecimalRemainderByZero_IsChecked()
    {
        var diags = await Analyze(Body("", "public static decimal M(decimal a, decimal b) => decimal.Remainder(a, b);"));
        Assert.DoesNotContain(diags, d => d.Id == "VER006");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("DivisionByZero"));
    }

    [Fact]
    public async Task CompilerGeneratedHasValue_IsModelled()
    {
        // The control-flow graph of `d ??= c` calls `d.HasValue`'s getter: a framework member the lowerer must model, not
        // refuse (and before #131 it was an unknown bool).
        var diags = await Analyze(Body("", """
            public static int M(int? b, int c)
            {
                Spec.Ensures<int>(r => r == (b.HasValue ? b.Value : c));
                int? d = b;
                d ??= c;
                return (int)d;
            }
            """));
        AssertClean(diags);
    }
}
