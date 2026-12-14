using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #350: the static initialization of a type that is not <c>[Verifiable]</c> but only computes values (constants,
/// built-in operators, listed .NET members, verified code with nothing to check at the call) can still throw: a division by
/// zero, an argument a .NET member does not accept, a dereference of null, an overflow in a checked context. Verified code
/// that relies on it (a read of a static field, a call of a static method, a construction) now proves it, as a
/// <c>[Verifiable]</c> type's static constructor is proved, and a goal it fails is reported where the code relies on it.
/// The witnesses are in <c>Soundness/Corpus/hiddencalls/static-initializer-*</c>.
/// </summary>
public class StaticInitializationProofTests
{
    private static Task<ImmutableArray<Diagnostic>> Analyze(string holder, string use = "return Holder.K == 1 ? 1 : 1;") =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using Verifiable.Contracts;
            public static class Holder
            {
                {{holder}}
            }
            [Verifiable]
            public static class Demo
            {
                public static int F()
                {
                    Spec.Ensures<int>(r => r == 1, "One.");
                    {{use}}
                }
            }
            """, [], buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsError(Diagnostic d) => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal);

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.False(diags.Any(d => IsError(d) || d.Severity == DiagnosticSeverity.Warning && d.Id.StartsWith("VER", StringComparison.Ordinal)), Show(diags));

    /// <summary>A VER102 reported in Demo.F (line 10 and below), where it reads the holder, naming the static initialization.</summary>
    private static void AssertRefutedAtTheUse(ImmutableArray<Diagnostic> diags) =>
        Assert.True(diags.Any(d => IsError(d) && string.Equals(d.Id, "VER102", StringComparison.Ordinal) &&
                                   d.Location.GetLineSpan().StartLinePosition.Line >= 9 &&
                                   d.GetMessage(CultureInfo.InvariantCulture).Contains("static initialization of 'Holder'", StringComparison.Ordinal)),
            Show(diags));

    [Theory]
    [InlineData("public static readonly int Z = 0; public static readonly int K = 10 / Z;")]
    [InlineData("public static readonly int Z = 0; public static readonly int K = 10 % Z;")]
    [InlineData("public static readonly string S = \"ab\".Substring(5); public static readonly int K = 1;")]
    [InlineData("public static readonly string? N = null; public static readonly int K = N!.Length;")]
    [InlineData("public static readonly int One = 1; public static readonly int K = checked(int.MaxValue + One);")]
    [InlineData("public static readonly long Big = long.MaxValue; public static readonly int K = checked((int)Big);")]
    [InlineData("public static int Z { get; } = 0; public static int K { get; } = 10 / Z;")]
    [InlineData("public static readonly int K; public static readonly int Z = 0; static Holder() { K = 10 / Z; }")]
    public async Task ThrowingStaticInitializer_IsRefutedWhereItIsRelied(string holder) => AssertRefutedAtTheUse(await Analyze(holder));

    [Fact]
    public async Task ThrowingStaticInitializer_BeforeAStaticMethodOfItsType_IsRefuted()
    {
        var diags = await Analyze("public static readonly int Z = 0; public static readonly int K = 10 / Z; [Verifiable] public static int One() { Spec.Ensures<int>(r => r == 1, \"One.\"); return 1; }", "return Holder.One();");
        AssertRefutedAtTheUse(diags);
    }

    // IsMatch on a static Regex reads its pattern from the declaration, not by lowering the read (review of #352).
    [Fact]
    public async Task ThrowingStaticInitializer_BeforeARegexOfItsType_IsRefused()
    {
        var diags = await Analyze(
            "public static readonly int Z = 0; public static readonly int K = 10 / Z; public static readonly System.Text.RegularExpressions.Regex Re = new(\"^a\\\\z\");",
            "return Holder.Re.IsMatch(\"a\") ? 1 : 1;");
        Assert.True(diags.Any(d => IsError(d) && d.Location.GetLineSpan().StartLinePosition.Line >= 9 &&
                                   d.GetMessage(CultureInfo.InvariantCulture).Contains("static initialization of 'Holder'", StringComparison.Ordinal)),
            Show(diags));
    }

    // A constant pattern the regex model reads builds without throwing; any other may throw ArgumentException.
    [Theory]
    [InlineData("^a\\\\z", false)]
    [InlineData("(", true)]
    public async Task ConstantRegexInAStaticInitializer_IsTrustedOnlyWithAPatternTheModelReads(string pattern, bool refused)
    {
        var diags = await Analyze($"public static readonly System.Text.RegularExpressions.Regex Re = new(\"{pattern}\"); public static readonly int K = 1;");
        Assert.True(refused == diags.Any(IsError), Show(diags));
    }

    [Fact]
    public async Task StaticInitializerThatCannotFail_Proves()
    {
        AssertProved(await Analyze(
            "public static readonly int K = 10 / 5; public static readonly string S = \"abc\".Substring(1); public static readonly int M; static Holder() { M = 84 / 2; }",
            "return Holder.K > 0 && Holder.M > 0 && Holder.S == \"bc\" ? 1 : 1;"));
    }

    [Fact]
    public async Task VerifiedMemberOfThePlainType_ProvesItsOwnInitializerOnce()
    {
        // A [Verifiable] member of the type is proved where it is declared; only the rest is proved for the reader.
        var diags = await Analyze("[Verifiable] public static readonly int K = 10 / 2; public static readonly int Z = 0; public static readonly int Q = 10 / Z;");
        AssertRefutedAtTheUse(diags);
    }

    [Fact]
    public async Task GoalsOfTheStaticInitialization_AreNotTheMethodsPremises()
    {
        // The method's own premises contradict: that is still found (VER105), though the static initialization's goals,
        // lowered on their own, come with premises of their own.
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync("""
            using Verifiable.Contracts;
            public static class Holder
            {
                public static readonly int K = 10 / 5;
            }
            [Verifiable]
            public static class Demo
            {
                public static int F(int x)
                {
                    Spec.Requires(x > 0 && x < 0, "Impossible.");
                    Spec.Ensures<int>(r => r == 1, "One.");
                    return Holder.K == 1 ? 1 : 1;
                }
            }
            """, [], buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.True(diags.Any(d => string.Equals(d.Id, "VER105", StringComparison.Ordinal)), Show(diags));
    }

    [Fact]
    public async Task StaticInitializationCycleThroughVerifiedMembers_IsRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync("""
            using Verifiable.Contracts;
            public static class A
            {
                public static readonly int K = B.Get();
                [Verifiable] public static int Get() { Spec.Ensures<int>(r => r == 1, "One."); return 1; }
            }
            public static class B
            {
                public static readonly int K = A.Get();
                [Verifiable] public static int Get() { Spec.Ensures<int>(r => r == 1, "One."); return 1; }
            }
            [Verifiable]
            public static class Demo
            {
                public static int F()
                {
                    Spec.Ensures<int>(r => r == 1, "One.");
                    return A.K == 1 ? 1 : 1;
                }
            }
            """, [], buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.True(diags.Any(d => IsError(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains("while it is still running", StringComparison.Ordinal)), Show(diags));
    }
}
