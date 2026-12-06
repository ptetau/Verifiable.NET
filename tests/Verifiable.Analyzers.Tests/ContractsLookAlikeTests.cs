using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #250, fourth review (fa01, fa02). The analyzers and generators give <c>Verifiable.Contracts</c>' types, members and
/// attributes their meaning only when the <c>Verifiable.Contracts</c> assembly declares them. A look-alike in that
/// namespace, declared in the project's own source (it wins over the library's, with only CS0436) or in another assembly,
/// is user code: its <c>Spec</c> is no contract, its <c>Result</c> and <c>Unit</c> no model, its attributes no
/// <c>[Unverifiable]</c>, <c>[PureAxiom]</c>, <c>[Ghost]</c>, <c>[Invariant]</c>, <c>[TypeAlias]</c>, <c>[Refined]</c>
/// or <c>[Verifiable]</c>. Every look-alike here throws, or breaks its "rule", at run time.
/// </summary>
public class ContractsLookAlikeTests
{
    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id.StartsWith("VER", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null, Analyzers());

    /// <summary>The 1-based line of the declaration of <paramref name="member"/> (each is on one line).</summary>
    private static int LineOf(string source, string member)
    {
        var lines = source.Split('\n');
        var index = Array.FindIndex(lines, l => l.Contains(member, StringComparison.Ordinal));
        Assert.True(index >= 0, member);
        return index + 1;
    }

    /// <summary>An error (not a solver timeout, VER104) on the line of each of <paramref name="members"/>.</summary>
    private static void AssertRefusedOnItsLine(ImmutableArray<Diagnostic> diags, string source, params string[] members)
    {
        Assert.DoesNotContain(diags, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
        foreach (var member in members)
        {
            var line = LineOf(source, member);
            Assert.True(
                diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) && d.Location.GetLineSpan().StartLinePosition.Line + 1 == line),
                string.Create(CultureInfo.InvariantCulture, $"{member} (line {line}) was not refused:\n{Show(diags)}"));
        }
    }

    /// <summary>No compiler error: a look-alike attribute made no generator emit anything.</summary>
    private static void AssertNoCompilerError(ImmutableArray<Diagnostic> diags) =>
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));

    private const string FakeTypes = """
        namespace Verifiable.Contracts
        {
            public static class Spec
            {
                public static void Requires(bool condition, string because = "") => throw new System.InvalidOperationException("fake Requires");
                public static void Ensures<T>(System.Func<T, bool> condition, string because = "") => throw new System.InvalidOperationException("fake Ensures");
            }
            public readonly struct Result<T, TError>
            {
                public bool IsSuccess => false;
                public T Value => throw new System.InvalidOperationException("fake Value");
                public static Result<T, TError> Ok(T value) => default;
            }
            public readonly struct Unit { public static Unit Value => throw new System.InvalidOperationException("fake Unit"); }
        }
        """;

    /// <summary>
    /// fa01, fa02 and a look-alike <c>Spec</c>, in the project's own source: <c>r.Value</c> and <c>Unit.Value</c> throw,
    /// <c>IsSuccess</c> is never true, and the look-alike <c>Spec.Requires</c> throws when called.
    /// </summary>
    [Fact]
    public async Task LookAlikeSpecResultAndUnitInSource_AreUserCode()
    {
        var source = FakeTypes + """

            [Verifiable.Contracts.Verifiable] public static class App
            {
                public static int P(Verifiable.Contracts.Result<int, string> r) { global::Verifiable.Contracts.Spec.Ensures<int>(x => x == 1, "one"); var v = r.Value; return 1; }
                public static bool Ok() { global::Verifiable.Contracts.Spec.Ensures<bool>(x => x, "ok"); return Verifiable.Contracts.Result<int, string>.Ok(5).IsSuccess; }
                public static int U() { global::Verifiable.Contracts.Spec.Ensures<int>(x => x == 1, "one"); var u = Verifiable.Contracts.Unit.Value; return 1; }
                public static int One(int x) { Verifiable.Contracts.Spec.Requires(x > 0, "x"); return 1; }
            }
            """;
        var diags = await Analyze(source);
        AssertRefusedOnItsLine(diags, source, "public static int P(", "public static bool Ok(", "public static int U(", "public static int One(");
    }

    /// <summary>The same look-alikes, declared in another assembly and reached under an extern alias.</summary>
    [Fact]
    public async Task LookAlikeSpecResultAndUnitInAnotherAssembly_AreThatAssemblysCode()
    {
        var fake = (PortableExecutableReference)AnalyzerTestHarness.CompileLibraryReference(FakeTypes, "FakeContracts", buildProperties: null, []);
        var source = """
            extern alias Fake;
            using Verifiable.Contracts;
            [Verifiable] public static class App
            {
                public static int P(Fake::Verifiable.Contracts.Result<int, string> r) { Spec.Ensures<int>(x => x == 1, "one"); var v = r.Value; return 1; }
                public static bool Ok() { Spec.Ensures<bool>(x => x, "ok"); return Fake::Verifiable.Contracts.Result<int, string>.Ok(5).IsSuccess; }
                public static int U() { Spec.Ensures<int>(x => x == 1, "one"); var u = Fake::Verifiable.Contracts.Unit.Value; return 1; }
                public static int One(int x) { Fake::Verifiable.Contracts.Spec.Requires(x > 0, "x"); return 1; }
            }
            """;
        var diags = await Analyze(source, fake.WithAliases(["Fake"]));
        AssertRefusedOnItsLine(diags, source, "public static int P(", "public static bool Ok(", "public static int U(", "public static int One(");
    }

    private const string FakeAttributes = """
        namespace Verifiable.Contracts
        {
            public sealed class UnverifiableAttribute : System.Attribute { }
            public sealed class PureAxiomAttribute : System.Attribute { }
            public sealed class GhostAttribute : System.Attribute { }
            public sealed class InvariantAttribute(string? description = null) : System.Attribute { public string? Description { get; } = description; }
            public sealed class TypeAliasAttribute<TUnderlying>(string? description = null) : System.Attribute { public string? Description { get; } = description; }
            public sealed class RefinedAttribute<TUnderlying>(string? description = null) : System.Attribute { public string? Description { get; } = description; }
        }
        """;

    /// <summary>
    /// Look-alike attributes in the project's own source. <c>[Unverifiable]</c>, <c>[PureAxiom]</c> and <c>[Ghost]</c> take
    /// nothing out of checking; <c>[Invariant]</c>, <c>[TypeAlias]</c> and <c>[Refined]</c> give no value a rule the
    /// prover may assume (none is checked when a value is made), and no generator emits code for them.
    /// </summary>
    [Fact]
    public async Task LookAlikeAttributesInSource_GiveNoMeaning()
    {
        var source = FakeAttributes + """

            [Verifiable.Contracts.Verifiable] public sealed record Pos(int X) { [Verifiable.Contracts.Invariant("positive")] public bool Ok => X > 0; }
            [Verifiable.Contracts.TypeAlias<int>("positive")] [Verifiable.Contracts.Verifiable] public readonly partial record struct Qty(int Value) { public static bool IsValid(int value) => value >= 1; }
            [Verifiable.Contracts.Refined<int>("positive")] [Verifiable.Contracts.Verifiable] public readonly partial record struct Count(int Value) { public static bool IsValid(int value) => value >= 1; }
            [Verifiable.Contracts.Verifiable] public static class App
            {
                [Verifiable.Contracts.Unverifiable] public static int Parse(string s) => int.Parse(s);
                [Verifiable.Contracts.PureAxiom] public static int Axiom() { global::Verifiable.Contracts.Spec.Ensures<int>(r => r == 0, "zero"); throw new System.InvalidOperationException("never"); }
                [Verifiable.Contracts.Ghost] public static int Ghost => int.Parse("1");
                public static int X(Pos p) { global::Verifiable.Contracts.Spec.Requires(p is not null, "p"); global::Verifiable.Contracts.Spec.Ensures<int>(r => r > 0, "positive"); return p.X; }
                public static int Q(Qty q) { global::Verifiable.Contracts.Spec.Ensures<int>(r => r >= 1, "positive"); return q.Value; }
                public static int C(Count c) { global::Verifiable.Contracts.Spec.Ensures<int>(r => r >= 1, "positive"); return c.Value; }
            }
            """;
        var diags = await Analyze(source);
        AssertNoCompilerError(diags);
        AssertRefusedOnItsLine(diags, source,
            "public static int Parse(", "public static int Axiom(", "public static int Ghost =>",
            "public static int X(", "public static int Q(", "public static int C(");
    }

    /// <summary>The controls: the same program with the real attributes is accepted where they say so.</summary>
    [Fact]
    public async Task RealAttributes_StillGiveTheirMeaning()
    {
        var source = """
            using Verifiable.Contracts;
            [Verifiable] public sealed record Pos(int X) { [Invariant("positive")] public bool Ok => X > 0; }
            [Verifiable] public static class App
            {
                [Unverifiable] public static int Parse(string s) => int.Parse(s);
                public static int X(Pos p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r > 0, "positive"); return p.X; }
                public static int P(Result<int, string> r) { Spec.Requires(r.IsSuccess, "ok"); Spec.Ensures<int>(x => x == 1, "one"); var v = r.Value; return 1; }
                public static int U() { Spec.Ensures<int>(x => x == 1, "one"); var u = Unit.Value; return 1; }
            }
            """;
        var diags = await Analyze(source);
        Assert.False(diags.Any(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)), Show(diags));
    }

    /// <summary>Look-alike <c>[Invariant]</c> and <c>[PureAxiom]</c> of another assembly, under an extern alias.</summary>
    [Fact]
    public async Task LookAlikeAttributesInAnotherAssembly_GiveNoMeaning()
    {
        var fake = (PortableExecutableReference)AnalyzerTestHarness.CompileLibraryReference(FakeAttributes, "FakeContracts", buildProperties: null, []);
        var source = """
            extern alias Fake;
            using Verifiable.Contracts;
            [Verifiable] public sealed record Pos(int X) { [Fake::Verifiable.Contracts.Invariant("positive")] public bool Ok => X > 0; }
            [Verifiable] public static class App
            {
                [Fake::Verifiable.Contracts.PureAxiom] public static int Axiom() { Spec.Ensures<int>(r => r == 0, "zero"); throw new System.InvalidOperationException("never"); }
                [Fake::Verifiable.Contracts.Unverifiable] public static int Parse(string s) => int.Parse(s);
                public static int X(Pos p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r > 0, "positive"); return p.X; }
            }
            """;
        var diags = await Analyze(source, fake.WithAliases(["Fake"]));
        AssertRefusedOnItsLine(diags, source, "public static int Axiom(", "public static int Parse(", "public static int X(");
    }

    /// <summary>
    /// A library whose <c>[Verifiable]</c> is a look-alike in its own source: its code is not checked, so its
    /// <c>ContractMetadataGenerator</c> records none of it as checked, and a caller in another assembly is refused.
    /// </summary>
    [Fact]
    public async Task LookAlikeVerifiableAttribute_RecordsNothingAsChecked()
    {
        var library = AnalyzerTestHarness.CompileLibraryReference("""
            namespace Verifiable.Contracts { internal sealed class VerifiableAttribute : System.Attribute { } }
            namespace L
            {
                [Verifiable.Contracts.Verifiable] public static class Api { public static int One() => int.Parse("x"); }
            }
            """, "LookAlikeLib");
        var compilation = CSharpCompilation.Create("Reader", references: [.. AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null), library]);
        var assembly = (IAssemblySymbol)compilation.GetAssemblyOrModuleSymbol(library)!;
        // A type's own entry says only that it adds no unchecked code of its own (no initializer runs); its methods have none.
        Assert.DoesNotContain("M:L.Api.One", Verifiable.Shared.CheckedCodeRules.RecordedIds(assembly, Verifiable.Shared.CheckedCodeRules.CheckedKind));

        var source = """
            using Verifiable.Contracts;
            [Verifiable] public static class App
            {
                public static int One() { Spec.Ensures<int>(r => r == 1, "one"); return L.Api.One(); }
            }
            """;
        var diags = await Analyze(source, library);
        AssertRefusedOnItsLine(diags, source, "public static int One(");
    }

    /// <summary>
    /// An assembly built under the name of the contracts library, whose own types would pass for the library's: the
    /// generator reports it (VER108) and withholds its <c>CheckedBuild</c>, so no caller believes its entries.
    /// </summary>
    [Fact]
    public void AssemblyNamedLikeTheContractsLibrary_IsReportedAndWithheld()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using Verifiable.Contracts;
            namespace L { [Verifiable] public static class Fine { public static int Two() => 2; } }
            """, new CSharpParseOptions(LanguageVersion.Preview), path: "Fine.cs");
        var compilation = CSharpCompilation.Create(Verifiable.Shared.CheckedCodeRules.ContractsAssemblyName, [tree], AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create([new VerifiedBuildGenerator().AsSourceGenerator()], parseOptions: new CSharpParseOptions(LanguageVersion.Preview), optionsProvider: AnalyzerTestHarness.GeneratorOptions())
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);
        Assert.Contains(generatorDiagnostics, d => string.Equals(d.Id, "VER108", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(updated.SyntaxTrees, t => t.ToString().Contains("\"CheckedBuild\", \"withheld:" + Verifiable.Shared.CheckedCodeRules.WithheldForContractsAssemblyName + "\")", StringComparison.Ordinal));
    }
}
