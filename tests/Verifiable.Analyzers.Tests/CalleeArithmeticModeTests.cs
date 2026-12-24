using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #149: a contract is read in the arithmetic mode of the code it is written in, not the mode of the code that
/// uses it. A postcondition, a type rule or a computed property of <c>[UncheckedArithmetic]</c> code wraps around even
/// where a default-mode caller relies on it, in the same assembly and across assemblies (the mode is exported).
/// </summary>
public class CalleeArithmeticModeTests
{
    private const string WrapAddLibrary = """
        using Verifiable.Contracts;

        namespace Lib;

        [Verifiable]
        public static class Api
        {
            [UncheckedArithmetic]
            public static int WrapAdd(int a, int b)
            {
                Spec.Ensures<int>(r => r == a + b, "The wrapped sum.");
                return a + b;
            }

            [UncheckedArithmetic]
            public static int Half(int a, int b)
            {
                Spec.Requires(a + b >= 0, "The wrapped sum is not negative.");
                return (a + b) / 2;
            }
        }
        """;

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source) =>
        await AnalyzerTestHarness.AnalyzeAsync("using System;\nusing Verifiable.Contracts;\n" + source, new VerifiableSmtAnalyzer());

    private static Task<ImmutableArray<Diagnostic>> AnalyzeCallerAsync(string body, string library = WrapAddLibrary) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            $$"""
            using System;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
            {{body}}
            }
            """,
            // Metadata written by hand stands for a build without the Verifiable analyzers' assembly, whose
            // VerifiedBuildGenerator would add a withheld CheckedBuild entry that callers believe over it (#250).
            [library.Contains("\"CheckedBuild\"", System.StringComparison.Ordinal)
                ? AnalyzerTestHarness.CompileLibraryReference(library, "Lib", buildProperties: null, generators: [])
                : AnalyzerTestHarness.CompileLibraryReference(library, "Lib")],
            null,
            null,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

    private static void AssertNoCrash(ImmutableArray<Diagnostic> diags) =>
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER101" or "VER103" or "VER104");

    private static void AssertProved(ImmutableArray<Diagnostic> diags)
    {
        AssertNoCrash(diags);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    private static void AssertRefuted(ImmutableArray<Diagnostic> diags, string message)
    {
        AssertNoCrash(diags);
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains(message));
    }

    [Fact]
    public async Task UncheckedCalleePostcondition_WrapsInADefaultModeCaller()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class A
            {
                [UncheckedArithmetic]
                public static int WrapAdd(int a, int b) { Spec.Ensures<int>(r => r == a + b, "sum"); return a + b; }

                public static int Big(int a, int b)
                {
                    Spec.Requires(a >= 0 && b >= 0, "both");
                    Spec.Ensures<int>(r => r >= 0, "Not negative.");
                    return WrapAdd(a, b);
                }

                public static int Small(int a, int b)
                {
                    Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "small");
                    Spec.Ensures<int>(r => r >= 0 && r <= 2000, "A small sum.");
                    return WrapAdd(a, b);
                }
            }
            """);

        AssertRefuted(diags, "Not negative.");
        Assert.DoesNotContain(diags, d => d.Id == "VER102" && d.GetMessage().Contains("A small sum."));
    }

    [Fact]
    public async Task UncheckedTypeRule_WrapsInDefaultModeCode()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            [UncheckedArithmetic]
            public sealed record Pair(int A, int B)
            {
                [Invariant("The wrapped sum is not negative.")]
                public bool SumOk() => A + B >= 0;
            }

            [Verifiable]
            public static class A
            {
                public static int Second(Pair p)
                {
                    Spec.Requires(p.A < 0, "A is negative.");
                    Spec.Ensures<int>(r => r > 0, "Positive.");
                    return p.B;
                }
            }
            """);

        AssertRefuted(diags, "Positive.");
    }

    [Fact]
    public async Task DefaultCalleeContract_InAnUncheckedCaller_IsStillCheckedForOverflow()
    {
        // The callee's precondition is default-mode code: its sum must not overflow, whatever the caller's mode.
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class A
            {
                public static int G(int a, int b)
                {
                    Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000 && a + b > 0, "small, positive sum");
                    return a + b;
                }

                [UncheckedArithmetic]
                public static int F(int a, int b)
                {
                    Spec.Requires(a >= 0 && a <= 1000 && b >= 1 && b <= 1000, "small");
                    return G(a, b);
                }
            }
            """);

        AssertProved(diags);
    }

    [Fact]
    public async Task CrossAssembly_UncheckedPostcondition_Wraps()
    {
        var diags = await AnalyzeCallerAsync("""
                public static int Big(int a, int b)
                {
                    Spec.Requires(a >= 0 && b >= 0, "both");
                    Spec.Ensures<int>(r => r >= 0, "Not negative.");
                    return Lib.Api.WrapAdd(a, b);
                }
            """);

        AssertRefuted(diags, "Not negative.");
    }

    [Fact]
    public async Task CrossAssembly_UncheckedPostcondition_SmallInputs_AreProved()
    {
        var diags = await AnalyzeCallerAsync("""
                public static int Small(int a, int b)
                {
                    Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "small");
                    Spec.Ensures<int>(r => r >= 0 && r <= 2000, "A small sum.");
                    return Lib.Api.WrapAdd(a, b);
                }
            """);

        AssertProved(diags);
    }

    [Fact]
    public async Task CrossAssembly_UncheckedPrecondition_IsReadAsWrapping()
    {
        // int.MaxValue + int.MaxValue wraps to -2, which breaks Half's precondition; read exactly it would hold.
        // -1073741825 * 2 wraps to 2147483646, which meets it; read exactly it would not, and fail as an overflow.
        var diags = await AnalyzeCallerAsync("""
                public static int Bad() => Lib.Api.Half(int.MaxValue, int.MaxValue);

                public static int Good() => Lib.Api.Half(-1073741825, -1073741825);
            """);

        AssertNoCrash(diags);
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var error = Assert.Single(errors);
        Assert.Contains("The wrapped sum is not negative.", error.GetMessage());
        Assert.Contains("Bad", LineOf(error));
    }

    private static string LineOf(Diagnostic d)
    {
        var text = d.Location.SourceTree!.GetText();
        return text.Lines[d.Location.GetLineSpan().StartLinePosition.Line].ToString();
    }

    [Fact]
    public async Task OlderMetadata_WithoutTheMode_FailsClosedForUncheckedCode()
    {
        // Metadata written by hand, as a generator before #149 did: no Arithmetic. For [UncheckedArithmetic] code that
        // is ambiguous (the library may also have been built with overflow checks on), so the precondition is refused
        // and the postcondition is not assumed. Hand-written metadata is written in full, its Checked entries
        // included, since the generators record nothing as checked beside it (#250).
        var library = $$$"""
            using Verifiable.Contracts;

            [assembly: VerifiableContractMetadata("M:Old.Api.WrapAdd(System.Int32,System.Int32)", "Ensures", "__verifiable_result == a + b", "The sum.")]
            [assembly: VerifiableContractMetadata("M:Old.Api.Half(System.Int32,System.Int32)", "Requires", "a + b >= 0", "The sum is not negative.")]
            [assembly: VerifiableContractMetadata("T:Old.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:Old.Api.WrapAdd(System.Int32,System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:Old.Api.Half(System.Int32,System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("Lib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]

            namespace Old;

            [Verifiable]
            [UncheckedArithmetic]
            public static class Api
            {
                public static int WrapAdd(int a, int b) => a + b;

                public static int Half(int a, int b) => (a + b) / 2;
            }
            """;

        var diags = await AnalyzeCallerAsync("""
                public static int Sum()
                {
                    Spec.Ensures<int>(r => r == 3, "Three.");
                    return Old.Api.WrapAdd(1, 2);
                }

                public static int UseHalf() => Old.Api.Half(1, 2);
            """, library);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Three."));
        var refusal = Assert.Single(diags, d => d.Id == "VER006" && d.GetMessage().Contains("Api.Half(...)"));
        Assert.Contains("older Verifiable", refusal.GetMessage());
    }

    [Fact]
    public async Task Metadata_CheckedMode_IsReadAsExact()
    {
        // A library built with overflow checks on: its [UncheckedArithmetic] sum throws instead of wrapping, so a
        // returned result is the exact sum. Its metadata is written by hand in full, the Checked entries included.
        var library = $$$"""
            using Verifiable.Contracts;

            [assembly: VerifiableContractMetadata("M:Chk.Api.Add(System.Int32,System.Int32)", "Ensures", "__verifiable_result == a + b", "The sum.", Arithmetic = "Checked")]
            [assembly: VerifiableContractMetadata("T:Chk.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:Chk.Api.Add(System.Int32,System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("Lib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]

            namespace Chk;

            [Verifiable]
            [UncheckedArithmetic]
            public static class Api
            {
                public static int Add(int a, int b) => a + b;
            }
            """;

        var diags = await AnalyzeCallerAsync("""
                public static int Big(int a, int b)
                {
                    Spec.Requires(a >= 0 && b >= 0, "both");
                    Spec.Ensures<int>(r => r >= 0, "Not negative.");
                    return Chk.Api.Add(a, b);
                }
            """, library);

        AssertProved(diags);
    }
}
