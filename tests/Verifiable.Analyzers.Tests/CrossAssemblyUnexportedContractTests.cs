using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #101: a precondition the library cannot export (it uses a private helper, a constant the canonicalizer
/// cannot write, another generator's member, or the member's shape is not exported) used to be left out of the
/// metadata, so callers in other assemblies were proved without it. Such calls now fail closed with VER006, and the
/// library build reports VER211 at the precondition (VER212 for a postcondition, which is only dropped).
/// </summary>
public class CrossAssemblyUnexportedContractTests
{
    private const string Library = """
        using System;
        using Verifiable.Contracts;

        namespace Lib;

        [ValueTable("2026-01-01", 100)]
        public static partial class Cap
        {
        }

        [Verifiable]
        public static class Api
        {
            public static int Private(int x)
            {
                Spec.Requires(Ok(x), "x must be positive.");
                return 100 / x;
            }

            private static bool Ok(int x) => x > 0;

            private const double Missing = double.NaN;

            public static int Constant(int x, double d)
            {
                Spec.Requires(x > 0 && d != Missing, "x is positive and d is a number.");
                return 100 / x;
            }

            public static int Generated(DateOnly asOf, int x)
            {
                Spec.Requires(x > 0 && x <= Cap.For(asOf), "Within the cap.");
                return 100 / x;
            }

            public static int When(int x, bool strict)
            {
                Spec.RequiresWhen(strict, Ok(x), "Strict callers pass a positive x.");
                return strict ? 100 / x : 0;
            }

            public static int Public(int x)
            {
                Spec.Requires(IsPositive(x), "x must be positive.");
                return 100 / x;
            }

            public static bool IsPositive(int x) => x > 0;

            public static int EnsuresPrivate(int x)
            {
                Spec.Requires(x > 0, "x must be positive.");
                Spec.Ensures<int>(r => Ok(r), "The result is positive.");
                var y = x;
                return y;
            }

            public static T Generic<T>(T value, int x)
            {
                Spec.Requires(x > 0, "x must be positive.");
                return value;
            }
        }

        [Verifiable]
        public sealed record Box
        {
            public Box(int size)
            {
                Spec.Requires(size > 0, "A box has a size.");
                Size = size;
            }

            public int Size { get; }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string body, string library = Library) =>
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

    private static void AssertRefused(ImmutableArray<Diagnostic> diags, string callee, params string[] reasonParts)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        var refusal = Assert.Single(diags, d => d.Id == "VER006" && d.GetMessage().Contains(callee));
        Assert.Equal(DiagnosticSeverity.Error, refusal.Severity);
        foreach (var part in reasonParts)
        {
            Assert.Contains(part, refusal.GetMessage());
        }
    }

    [Fact]
    public async Task PrivateHelperPrecondition_BrokenByCaller_IsRefused()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Private(0);
            """);

        AssertRefused(diags, "Api.Private(...)", "Ok(x)", "private", "x must be positive.");
    }

    [Fact]
    public async Task PrivateHelperPrecondition_EvenAMetCall_IsRefused()
    {
        // The caller cannot be checked against a precondition the prover does not have, whatever it passes.
        var diags = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Private(5);
            """);

        AssertRefused(diags, "Api.Private(...)", "private");
    }

    [Fact]
    public async Task UnwritableConstantPrecondition_IsRefused()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Constant(0, 1.0);
            """);

        AssertRefused(diags, "Api.Constant(...)", "Missing", "cannot be written out");
    }

    [Fact]
    public async Task OtherGeneratorMemberPrecondition_IsRefused()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Generated(new DateOnly(2026, 2, 1), 0);
            """);

        AssertRefused(diags, "Api.Generated(...)", "Cap.For(asOf)", "another source generator");
    }

    [Fact]
    public async Task RequiresWhenWithPrivateHelper_IsRefused()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => Lib.Api.When(0, true);
            """);

        AssertRefused(diags, "Api.When(...)", "private");
    }

    [Fact]
    public async Task GenericMethodAndConstructorPreconditions_AreChecked()
    {
        // The preconditions of generic methods are exported since #203, and checked like any other.
        var generic = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Generic(1, 0);
            """);
        Assert.DoesNotContain(generic, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(generic, d => d.Id == "VER102" && d.GetMessage().Contains("x must be positive."));
        var met = await AnalyzeAsync("""
                public static string Use() => Lib.Api.Generic("a", 1);
            """);
        Assert.Empty(met.Where(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error));

        // Constructor preconditions were marked and refused here until #104; they are exported and checked now.
        var ctor = await AnalyzeAsync("""
                public static int Use() => new Lib.Box(0).Size;
            """);
        Assert.DoesNotContain(ctor, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(ctor, d => d.Id == "VER102" && d.GetMessage().Contains("A box has a size."));
    }

    [Fact]
    public async Task ExportedPrecondition_IsStillProvedAndRefuted()
    {
        var broken = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Public(0);
            """);
        Assert.DoesNotContain(broken, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.Contains(broken, d => d.Id == "VER102" && d.GetMessage().Contains("x must be positive."));

        var met = await AnalyzeAsync("""
                public static int Use() => Lib.Api.Public(5);
            """);
        Assert.Empty(met.Where(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public async Task DroppedPostcondition_DoesNotRefuseTheCall()
    {
        var diags = await AnalyzeAsync("""
                public static int Use() => Lib.Api.EnsuresPrivate(5);
            """);

        Assert.Empty(diags.Where(d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public async Task LibraryBuild_ReportsEachContractThatCannotBeExported()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            Library, null, null, null, new VerifiableGatekeeperAnalyzer());

        var pre = diags.Where(d => d.Id == "VER211").ToList();
        Assert.All(pre, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(pre, d => d.GetMessage().Contains("Spec.Requires(Ok(x)") && d.GetMessage().Contains("`Api.Ok(int)`, which is private") &&
                                  d.GetMessage().Contains("Make every helper the contract uses public"));
        Assert.Contains(pre, d => d.GetMessage().Contains("Missing") && d.GetMessage().Contains("cannot be written out"));
        Assert.Contains(pre, d => d.GetMessage().Contains("Cap.For(asOf)"));
        Assert.Contains(pre, d => d.GetMessage().Contains("Spec.RequiresWhen(strict, Ok(x)"));
        Assert.DoesNotContain(pre, d => d.GetMessage().Contains("IsPositive") || d.GetMessage().Contains("Box.Box(int)") ||
                                        d.GetMessage().Contains("Api.Generic<T>(T, int)"));
        Assert.Equal(4, pre.Count);

        var post = Assert.Single(diags, d => d.Id == "VER212");
        Assert.Equal(DiagnosticSeverity.Info, post.Severity);
        Assert.Contains("The result is positive.", post.GetMessage());
    }

    [Fact]
    public async Task OlderMetadata_PreconditionThatDoesNotCompileHere_IsRefused()
    {
        // Metadata written by hand, as an older generator could have: the expression names a private member, so it
        // cannot be read in the calling compilation. It used to be dropped silently.
        var library = $$$"""
            using Verifiable.Contracts;

            [assembly: VerifiableContractMetadata("M:Old.Api.F(System.Int32)", "Requires", "global::Old.Api.Hidden(x)", "x is checked.")]
            [assembly: VerifiableContractMetadata("Lib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]

            namespace Old;

            [Verifiable]
            public static class Api
            {
                public static int F(int x) => x;

                private static bool Hidden(int x) => x > 0;
            }
            """;

        var diags = await AnalyzeAsync("""
                public static int Use() => Old.Api.F(0);
            """, library);

        AssertRefused(diags, "Api.F(...)", "global::Old.Api.Hidden(x)", "cannot be read in this compilation");
    }

    [Fact]
    public async Task OlderMetadata_PreconditionThatDoesNotParse_IsRefused()
    {
        // No stub can be written for an expression that is not C#, so nothing is parsed or bound; the precondition
        // still fails closed rather than being dropped.
        var library = $$$"""
            using Verifiable.Contracts;

            [assembly: VerifiableContractMetadata("M:Old.Api.F(System.Int32)", "Requires", "x >", "x is checked.")]
            [assembly: VerifiableContractMetadata("Lib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]

            namespace Old;

            [Verifiable]
            public static class Api
            {
                public static int F(int x) => x;
            }
            """;

        var diags = await AnalyzeAsync("""
                public static int Use() => Old.Api.F(0);
            """, library);

        AssertRefused(diags, "Api.F(...)", "x >", "cannot be read in this compilation");
    }

    [Fact]
    public async Task OlderMetadata_RequiresKeyedOnAType_IsIgnored()
    {
        // A Requires entry belongs to a method or a property; one keyed on a type names neither, so it is passed over
        // and the method it sits beside keeps only its own contract.
        const string library = """
            using Verifiable.Contracts;

            [assembly: VerifiableContractMetadata("T:Old.Api", "Requires", "false", "Keyed on the type.")]

            namespace Old;

            [Verifiable]
            public static class Api
            {
                public static int F(int x) => x;
            }
            """;

        var diags = await AnalyzeAsync("""
                public static int Use() => Old.Api.F(0);
            """, library);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104" or "VER006");
        Assert.DoesNotContain(diags, d => d.GetMessage().Contains("Keyed on the type."));
    }

    [Fact]
    public async Task NotExportedMarker_WithoutItsReason_StillRefusesTheCall()
    {
        // An analyzer that does not know `NotExported` reads the marker as a plain `Requires(false)`: no call can be
        // proved against it, so old analyzers reading new metadata are not more permissive. The metadata is written by
        // hand in full, the Checked entries included (#250).
        var library = $$$"""
            using Verifiable.Contracts;

            [assembly: VerifiableContractMetadata("M:Marked.Api.F(System.Int32)", "Requires", "false", "This precondition could not be exported.")]
            [assembly: VerifiableContractMetadata("T:Marked.Api", "Checked", "true")]
            [assembly: VerifiableContractMetadata("M:Marked.Api.F(System.Int32)", "Checked", "true")]
            [assembly: VerifiableContractMetadata("Lib", "CheckedBuild", "{{{Verifiable.Shared.CheckedCodeRules.CheckedBuildStamp}}}")]

            namespace Marked;

            [Verifiable]
            public static class Api
            {
                public static int F(int x) => x;
            }
            """;

        var diags = await AnalyzeAsync("""
                public static int Use() => Marked.Api.F(5);
            """, library);

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("This precondition could not be exported."));
    }
}
