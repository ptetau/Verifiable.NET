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
}
