using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Generators.Tests;

/// <summary>
/// Issue #101: a precondition the contract export cannot write is not left out. It becomes a fail-closed marker
/// (a <c>Requires</c> of <c>false</c> carrying <c>NotExported</c>) and VER211; a postcondition is dropped with VER212.
/// </summary>
public class ContractMetadataExportTests
{
    private static (string Metadata, ImmutableArray<Diagnostic> Diagnostics) Run(string source, string? extraSource = null)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = new[] { source, extraSource }.Where(s => s is not null).Select(s => CSharpSyntaxTree.ParseText(s!, parse)).ToList();
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .ToList<MetadataReference>();
        refs.Add(MetadataReference.CreateFromFile(typeof(VerifiableAttribute).Assembly.Location));

        var compilation = CSharpCompilation.Create(
            "ExportTest",
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new ContractMetadataGenerator().AsSourceGenerator()],
            parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var metadata = string.Concat(driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()));
        return (metadata, diagnostics);
    }

    [Fact]
    public void PrivateHelperInRequires_WritesFailClosedMarker_AndVER211()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Requires(Ok(x), "x must be positive.");
                    Spec.Requires(x < 1000, "x is small.");
                    return 100 / x;
                }

                private static bool Ok(int x) => x > 0;
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Api.F(System.Int32)\", \"Requires\", \"false\"", metadata);
        Assert.Contains("ExprTree = \"{\\\"op\\\":\\\"const\\\",\\\"type\\\":\\\"bool\\\",\\\"value\\\":\\\"false\\\"}\"", metadata);
        Assert.Contains("NotExported = \"the precondition `Spec.Requires(Ok(x), \\\"x must be positive.\\\")` (\\\"x must be positive.\\\") cannot be exported: it uses `Api.Ok(int)`, which is private\"", metadata);
        // The precondition that can be exported still is.
        Assert.Contains("\"Requires\", \"x < 1000\", \"x is small.\"", metadata);

        var d = Assert.Single(diags, x => x.Id == "VER211");
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Contains("Spec.Requires(Ok(x)", d.GetMessage());
        Assert.Contains("`Api.F(int)`", d.GetMessage());
        Assert.Contains("which is private", d.GetMessage());
        Assert.Contains("Fix: Make every helper the contract uses public", d.GetMessage());
    }

    [Fact]
    public void EverythingExportable_NoMarkerAndNoDiagnostic()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Requires(Ok(x), "x must be positive.");
                    Spec.Ensures<int>(r => Ok(r), "The result is positive.");
                    return x;
                }

                public static bool Ok(int x) => x > 0;
            }
            """);

        Assert.DoesNotContain("NotExported", metadata);
        Assert.Contains("\"Requires\", \"global::Lib.Api.Ok(x)\"", metadata);
        Assert.Contains("\"Ensures\", \"global::Lib.Api.Ok(__verifiable_result)\"", metadata);
        Assert.DoesNotContain(diags, x => x.Id is "VER211" or "VER212");
    }

    [Fact]
    public void InternalHelper_IsExportedOnlyWithInternalsVisibleTo()
    {
        const string source = """
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Requires(Ok(x), "x must be positive.");
                    return 100 / x;
                }

                internal static bool Ok(int x) => x > 0;
            }
            """;

        var (without, withoutDiags) = Run(source);
        Assert.Contains("this assembly has no [InternalsVisibleTo]", Assert.Single(withoutDiags, x => x.Id == "VER211").GetMessage());
        Assert.Contains("NotExported", without);

        var (with, withDiags) = Run(source, "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App\")]");
        Assert.DoesNotContain(withDiags, x => x.Id == "VER211");
        Assert.DoesNotContain("NotExported", with);
    }

    [Fact]
    public void PrivateHelperInEnsures_IsDroppedWithVER212_NoMarker()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x)
                {
                    Spec.Ensures<int>(r => Ok(r), "The result is positive.");
                    return x > 0 ? x : 1;
                }

                private static bool Ok(int x) => x > 0;
            }
            """);

        Assert.DoesNotContain("NotExported", metadata);
        Assert.DoesNotContain("\"Ensures\"", metadata);
        Assert.DoesNotContain(diags, x => x.Id == "VER211");
        var d = Assert.Single(diags, x => x.Id == "VER212");
        Assert.Equal(DiagnosticSeverity.Info, d.Severity);
        Assert.Contains("which is private", d.GetMessage());
    }

    [Fact]
    public void ConstructorAndGenericPreconditions_AreMarked()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public sealed record Box
            {
                public Box(int size)
                {
                    Spec.Requires(size > 0, "A box has a size.");
                    Size = size;
                }

                public int Size { get; }

                public static T Pick<T>(T value, int x)
                {
                    Spec.Requires(x > 0, "x is positive.");
                    return value;
                }

                private static int Hidden(int x)
                {
                    Spec.Requires(x > 0, "Not callable from outside, so not exported.");
                    return x;
                }
            }
            """);

        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Box.#ctor(System.Int32)\", \"Requires\", \"false\"", metadata);
        Assert.Contains("VerifiableContractMetadata(\"M:Lib.Box.Pick``1(``0,System.Int32)\", \"Requires\", \"false\"", metadata);
        Assert.DoesNotContain("Hidden", metadata);
        Assert.Equal(2, diags.Count(x => x.Id == "VER211"));
    }

    [Fact]
    public void EachUnexportedPrecondition_GetsItsOwnMarker()
    {
        var (metadata, diags) = Run("""
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Api
            {
                public static int F(int x, int y)
                {
                    Spec.Requires(Ok(x), "x is fine.");
                    Spec.Requires(Ok(y), "y is fine.");
                    return x + y > 0 ? 1 : 0;
                }

                private static bool Ok(int x) => x > 0 && x < 100;
            }
            """);

        Assert.Equal(2, metadata.Split(", NotExported = ").Length - 1);
        Assert.Contains("Ok(x)", metadata);
        Assert.Contains("Ok(y)", metadata);
        Assert.Equal(2, diags.Count(x => x.Id == "VER211"));
    }
}
