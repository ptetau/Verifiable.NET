using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #116. Static field and property initializers run in the type's static constructor, but were not checked at
/// all, so <c>static readonly int K = Inv(0);</c> passed although <c>Inv</c> requires a positive argument. They are
/// now lowered in the static constructor (the written one, or the one the compiler makes for them) and checked like
/// its body: callee preconditions, division, overflow. A static readonly field's value is still not assumed where it
/// is read, in another initializer either.
/// </summary>
public class StaticInitializerTests
{
    private const string Helpers = """
        [Verifiable]
        public static class H
        {
            public static int Inv(int n)
            {
                Spec.Requires(n > 0, "A positive divisor.");
                return 100 / n;
            }

            public static int Max()
            {
                Spec.Ensures<int>(r => r == int.MaxValue, "The largest int.");
                return int.MaxValue;
            }
        }
        """;

    private static async Task<Diagnostic[]> Analyze(string types) =>
        (await AnalyzerTestHarness.AnalyzeAsync(
            $$"""
            using Verifiable.Contracts;
            namespace Sample;

            {{Helpers}}

            {{types}}
            """,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static async Task AssertClean(string types)
    {
        var diags = await Analyze(types);
        Assert.True(diags.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    private static async Task AssertRefuted(string types, string because)
    {
        var diags = await Analyze(types);
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains(because)),
            $"expected VER102 ({because}), got:\n" + Show(diags));
    }

    [Fact]
    public Task StaticReadonlyField_BreakingACalleePrecondition_IsRefuted() => AssertRefuted(
        "[Verifiable] public static class S { public static readonly int K = H.Inv(0); }", "A positive divisor.");

    [Fact]
    public Task StaticReadonlyField_MeetingTheCalleePrecondition_IsClean() => AssertClean(
        "[Verifiable] public static class S { public static readonly int K = H.Inv(5); }");

    [Fact]
    public Task StaticPropertyInitializer_IsChecked() => AssertRefuted(
        "[Verifiable] public static class S { public static int P { get; } = H.Inv(0); }", "A positive divisor.");

    [Fact]
    public Task StaticInitializerOfARecord_IsChecked() => AssertRefuted(
        "[Verifiable] public sealed record R(int A) { public static readonly int K = H.Inv(0); }", "A positive divisor.");

    [Fact]
    public Task StaticInitializerNextToAWrittenStaticConstructor_IsChecked() => AssertRefuted("""
        [Verifiable]
        public static class S
        {
            public static readonly int K = H.Inv(0);
            public static readonly int J;
            static S() { J = 1; }
        }
        """, "A positive divisor.");

    [Fact]
    public Task StaticConstructorBody_IsChecked() => AssertRefuted("""
        [Verifiable]
        public static class S
        {
            public static readonly int K;
            static S() { K = H.Inv(0); }
        }
        """, "A positive divisor.");

    [Fact]
    public Task CheckedOverflowInAStaticInitializer_IsRefuted() => AssertRefuted(
        "[Verifiable] public static class S { public static readonly int K = checked(H.Max() + 1); }", "overflow");

    [Fact]
    public async Task ReadingAnotherStaticReadonlyField_DoesNotAssumeItsInitializer()
    {
        // The value of Z is not assumed (a static constructor could change it, and nothing proves the order), so
        // the division is refuted even though Z is initialized with 1.
        await AssertRefuted("""
            [Verifiable]
            public static class S
            {
                public static readonly int Z = 1;
                public static readonly int D = 100 / Z;
            }
            """, "Divisor must be non-zero");
        await AssertClean("""
            [Verifiable]
            public static class S
            {
                public static readonly int Z = 1;
                public static readonly int D = Z > 0 ? 100 / Z : 0;
            }
            """);
    }

    [Fact]
    public Task StaticInitializerOutsideVerifiableScope_IsNotChecked() => AssertClean(
        "public static class S { public static readonly int K = H.Inv(0); }");

    [Fact]
    public Task ConstantFieldsAndEnumMembers_AreClean() => AssertClean("""
        [Verifiable]
        public static class S
        {
            public const int K = 100 / 4;
        }

        public enum E { A = 1, B = A + 1 }
        """);
}
