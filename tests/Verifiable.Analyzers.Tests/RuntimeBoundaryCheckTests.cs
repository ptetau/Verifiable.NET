using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>&lt;VerifiableRuntimeBoundaryChecks&gt;</c> (#205): with it, the build defines <c>VERIFIABLE_RUNTIME_CHECKS</c>, so the
/// <c>Spec.Requires</c> and <c>Spec.RequiresWhen</c> calls stay in the compiled code and a caller that breaks a
/// precondition gets a <see cref="PreconditionViolationException"/>. Without it the compiler removes them, so the
/// output is the same bytes as code without them.
/// </summary>
public class RuntimeBoundaryCheckTests
{
    private const string Source = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Rates
        {
            public static int Price(int nights, int discount)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Stays are from 1 to 30 nights.", clause: "C1");
                Spec.RequiresWhen(nights > 7, discount >= 0 && discount <= 10, "Long stays get a discount of at most 10 a night.");
                Spec.Ensures<int>(r => r >= 0, "A price is never negative.");
                return nights * (100 - (nights > 7 ? discount : 0));
            }
        }
        """;

    private static readonly string Stripped = Source.ReplaceLineEndings("\n")
        .Replace("        Spec.Requires(nights >= 1 && nights <= 30, \"Stays are from 1 to 30 nights.\", clause: \"C1\");\n", string.Empty)
        .Replace("        Spec.RequiresWhen(nights > 7, discount >= 0 && discount <= 10, \"Long stays get a discount of at most 10 a night.\");\n", string.Empty);

    private const string Symbol = "VERIFIABLE_RUNTIME_CHECKS";

    private static CSharpCompilation Compile(string source, params string[] symbols) => Compile(source, generators: true, symbols);

    private static CSharpCompilation Compile(string source, bool generators, params string[] symbols)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: symbols);
        var compilation = CSharpCompilation.Create(
            "Boundary",
            [CSharpSyntaxTree.ParseText(source, parse, path: "Rates.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, deterministic: true));
        if (!generators) return compilation;
        GeneratorDriver driver = CSharpGeneratorDriver.Create(AnalyzerTestHarness.CreateDefaultGenerators(null), parseOptions: parse);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        return (CSharpCompilation)updated;
    }

    private static string[] GeneratedSources(string source, params string[] symbols) =>
        Compile(source, symbols).SyntaxTrees.Where(t => t.FilePath != "Rates.cs")
            .OrderBy(t => t.FilePath, StringComparer.Ordinal)
            .Select(t => t.FilePath + "\n" + t.GetText())
            .ToArray();

    private static byte[] Emit(CSharpCompilation compilation)
    {
        using var pe = new MemoryStream();
        var result = compilation.Emit(pe);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return pe.ToArray();
    }

    private static Func<int, int, int> Load(byte[] image)
    {
        var context = new AssemblyLoadContext("boundary-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        context.Resolving += (ctx, name) => name.Name == typeof(Spec).Assembly.GetName().Name ? typeof(Spec).Assembly : null;
        var assembly = context.LoadFromStream(new MemoryStream(image));
        var method = assembly.GetType("Rates")!.GetMethod("Price", BindingFlags.Public | BindingFlags.Static)!;
        return (nights, discount) =>
        {
            try
            {
                return (int)method.Invoke(null, [nights, discount])!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        };
    }

    [Fact]
    public void Off_TheCompiledCodeIsTheSameBytesAsCodeWithoutThePreconditions()
    {
        Assert.NotEqual(Source.ReplaceLineEndings("\n"), Stripped);
        Assert.Equal(Emit(Compile(Stripped, generators: false)), Emit(Compile(Source, generators: false)));

        // And nothing is checked: a call that breaks the precondition runs the body.
        var price = Load(Emit(Compile(Source)));
        Assert.Equal(-100, price(-1, 0));
    }

    [Fact]
    public void On_ABrokenPreconditionThrows_WithItsReasonAndClause()
    {
        var price = Load(Emit(Compile(Source, Symbol)));

        Assert.Equal(300, price(3, 50)); // RequiresWhen does not apply to short stays
        Assert.Equal(720, price(8, 10));

        var tooLong = Assert.Throws<PreconditionViolationException>(() => price(31, 0));
        Assert.Equal("Stays are from 1 to 30 nights.", tooLong.Because);
        Assert.Equal("C1", tooLong.Clause);
        Assert.Contains("Stays are from 1 to 30 nights. (clause C1)", tooLong.Message, StringComparison.Ordinal);
        Assert.Contains("VerifiableRuntimeBoundaryChecks", tooLong.Message, StringComparison.Ordinal);

        var discount = Assert.Throws<PreconditionViolationException>(() => price(8, 50));
        Assert.Equal("Long stays get a discount of at most 10 a night.", discount.Because);
        Assert.Null(discount.Clause);
        Assert.IsAssignableFrom<ArgumentException>(discount);
    }

    [Fact]
    public async Task On_TheProofIsUnchanged()
    {
        var compilation = Compile(Source, Symbol);
        var diagnostics = await compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()))
            .GetAllDiagnosticsAsync();

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error || d.Id.StartsWith("VER", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildProps_DefineTheSymbolOnlyWhenThePropertyIsOn()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln"))) dir = dir.Parent;
        var props = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Verifiable.NET", "build", "Verifiable.NET.props"));

        Assert.Contains("<CompilerVisibleProperty Include=\"VerifiableRuntimeBoundaryChecks\" />", props, StringComparison.Ordinal);
        Assert.Contains("Condition=\"'$(VerifiableRuntimeBoundaryChecks)' == 'true' or '$(VerifiableRuntimeBoundaryChecks)' == '1'\"", props, StringComparison.Ordinal);
        Assert.Contains("<DefineConstants>$(DefineConstants);" + Symbol + "</DefineConstants>", props, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGeneratedCode_IsTheSameBytesOnAndOff()
    {
        var off = GeneratedSources(Source);
        Assert.NotEmpty(off);
        Assert.Equal(off, GeneratedSources(Source, Symbol));
    }
}
