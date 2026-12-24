using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #364, slice S5: everything the prover assumes rests on a proof. Every <see cref="Justification"/> and every <see cref="PremiseKind"/>
/// has a row. A row is a program that is proved, and the same program with the matching proof removed, which is refused; or, where no
/// program can remove the fact (type domain, modelled), the translation-validation class that backs it. Every place a value can come
/// from has a row too. A row that is proved and throws is pinned as a gap.
/// </summary>
public partial class JustificationTests
{
    [Fact]
    public void EveryPremiseKind_HasARow() =>
        AssertSame(Enum.GetNames<PremiseKind>(), Proofs.Keys.Concat(Backed.Keys).Concat(NeverInABuild.Keys).Select(k => k.ToString()));

    [Fact]
    public void EveryJustification_HasARow()
    {
        AssertSame(Enum.GetNames<Justification>(), Justifications.Keys.Select(k => k.ToString()));
        foreach (var (justification, row) in Justifications)
        {
            var kinds = PremiseLedger.Rows.Where(r => r.Justification == justification).Select(r => r.Kind).ToList();
            var wrong = kinds.Where(k => row.Sort switch
            {
                RowSort.Removal => !Proofs.ContainsKey(k),
                RowSort.Backed => !Backed.ContainsKey(k),
                RowSort.Never => !NeverInABuild.ContainsKey(k),
                _ => true,
            }).ToList();
            Assert.True(wrong.Count == 0, $"{justification}: the row of {string.Join(", ", wrong)} is of another sort than the justification needs.");
            Assert.True(kinds.Count > 0 != (row.WhyNoKind is not null), $"{justification}: a reason is given exactly when no ledger row has it.");
        }
    }

    public static TheoryData<string> ProofKinds => [.. Proofs.Keys.Select(k => k.ToString()).Order(StringComparer.Ordinal)];

    public static TheoryData<string> BackedKinds => [.. Backed.Keys.Select(k => k.ToString()).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(ProofKinds))]
    public async Task AnAssumedFact_IsRefusedWithoutItsProof(string kind)
    {
        var row = Proofs[Enum.Parse<PremiseKind>(kind)];
        var control = Program(row.Declarations.Replace("{P}", row.Proof, StringComparison.Ordinal));
        await AssertProved(control);
        Assert.Contains(kind, PremiseKindsOf(control));
        await AssertRefused(row);
    }

    [Theory]
    [MemberData(nameof(BackedKinds))]
    public async Task ABackedFact_IsUsedByAProgram_AndItsClassCoversIt(string kind)
    {
        var row = Backed[Enum.Parse<PremiseKind>(kind)];
        var program = Program(row.Declarations);
        await AssertProved(program);
        Assert.Contains(kind, PremiseKindsOf(program));

        Assert.True(PremiseLedger.TryGet(kind, out var ledger));
        Assert.Equal(row.Class, ledger.BackingTest);
        Assert.Contains(typeof(JustificationTests).Assembly.GetTypes(), t => t.IsPublic && string.Equals(t.Name, row.Class, StringComparison.Ordinal));

        var folder = Path.Combine(FindRepoRoot(), "tests", "Verifiable.Analyzers.Tests");
        var sources = row.Files.Split(' ').SelectMany(pattern => Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories)).ToList();
        Assert.NotEmpty(sources);
        var covered = sources.Exists(f => File.ReadAllText(f).Contains(row.Token, StringComparison.Ordinal));
        // An uncovered row is pinned: the class that the ledger names does not generate the construct. Cover it, then change the row.
        Assert.True(covered == !row.Uncovered, $"{row.Class} ({row.Files}) {(covered ? "now has" : "does not have")} '{row.Token}': change the row of {kind}.");
    }

    [Fact]
    public void AQueryPremise_IsInNoBuild()
    {
        var sources = Proofs.Values.Select(r => Program(r.Declarations.Replace("{P}", r.Proof, StringComparison.Ordinal)));
        foreach (var source in sources.Concat(Backed.Values.Select(r => Program(r.Declarations))))
        {
            Assert.DoesNotContain(nameof(PremiseKind.QueryAssumption), PremiseKindsOf(source));
        }
    }

    public static TheoryData<string> Sources => [.. ValueSources.Keys.Order(StringComparer.Ordinal)];

    public static TheoryData<string> GapNames => [.. Gaps.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task AValueFromEachSource_IsRefusedWithoutItsProof(string source)
    {
        var row = ValueSources[source];
        await AssertProved(Program(row.Declarations.Replace("{P}", row.Proof, StringComparison.Ordinal)));
        await AssertRefused(row);
    }

    /// <summary>A source out of a library: the same library, built as a checked build and not, is what proves or does not prove the guarantee.</summary>
    [Fact]
    public async Task AValueOutOfALibrary_IsTrustedOnlyFromACheckedBuild()
    {
        const string Library = """
            using Verifiable.Contracts;
            [assembly: Verifiable]
            namespace Lib;
            public sealed record Square(int Size);
            public static class Shop
            {
                public static Square Make() { Spec.Ensures<Square>(s => s.Size == 1, "one"); return new Square(1); }
            }
            """;
        const string Caller = """
            using Verifiable.Contracts;
            [assembly: Verifiable]
            namespace N;
            public static class P { public static int M() { Spec.Ensures<int>(r => r == 1, "s"); return Lib.Shop.Make().Size; } }
            """;
        Assert.Empty(await Errors(Caller, AnalyzerTestHarness.CompileLibraryReference(Library, "Lib", AnalyzerTestHarness.CheckedBuild, generators: null)));
        var refused = await Errors(Caller, AnalyzerTestHarness.CompileLibraryReference(Library, "Lib", AnalyzerTestHarness.CheckedBuild, generators: null,
            o => o.WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal) { ["VER102"] = ReportDiagnostic.Suppress })));
        Assert.True(refused.Count > 0 && refused.TrueForAll(d => Is(d, "VER101", "does not record it as checked")), Show(refused));
    }

    /// <summary>Pins each open false proof of #364: fixing one turns its program red, and its row must then change.</summary>
    [Theory]
    [MemberData(nameof(GapNames))]
    public async Task AGap_IsStillProved_AndThrows(string name)
    {
        var source = Program(Gaps[name]);
        await AssertProved(source);

        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness364", buildProperties: null, generators: [], extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("justification-" + name, isCollectible: true);
        context.Resolving += (_, n) => string.Equals(n.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        var shell = context.LoadFromStream(pe).GetType("N.P", throwOnError: true)!.GetMethod("Shell")!;
        var thrown = Assert.Throws<TargetInvocationException>(() => shell.Invoke(obj: null, parameters: null));
        Assert.IsType<NullReferenceException>(thrown.InnerException);
    }

    private static string Program(string declarations) => $$"""
        using System;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;
        [assembly: Verifiable]
        namespace N
        {
        {{declarations}}
        }
        """;

    private static async Task AssertProved(string source)
    {
        var errors = await Errors(source).ConfigureAwait(false);
        Assert.True(errors.Count == 0, $"Not proved:\n{Show(errors)}\n{source}");
    }

    /// <summary>Every error is a pinned one, and each pinned one is there, so the program is not refused for another cause as well.</summary>
    private static async Task AssertRefused(Proof364 row)
    {
        var source = Program(row.Declarations.Replace("{P}", row.Removed, StringComparison.Ordinal));
        var errors = await Errors(source).ConfigureAwait(false);
        (string Id, string Reason)[] pinned = row.Also is { } also ? [(row.Id, row.Reason), also] : [(row.Id, row.Reason)];
        Assert.True(
            errors.TrueForAll(d => pinned.Any(p => Is(d, p.Id, p.Reason))) && pinned.All(p => errors.Exists(d => Is(d, p.Id, p.Reason))),
            $"Not refused only by {string.Join(" and ", pinned.Select(p => $"{p.Id} '{p.Reason}'"))}:\n{Show(errors)}\n{source}");
    }

    private static bool Is(Diagnostic d, string id, string reason) =>
        string.Equals(d.Id, id, StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(reason, StringComparison.Ordinal);

    /// <summary>The errors of the gatekeeper and the prover, VER104 left out. A program that does not compile fails the test.</summary>
    private static async Task<List<Diagnostic>> Errors(string source, params MetadataReference[] references)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false);
        var errors = diags.Where(d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(errors, d => d.Id is "AD0001" or "VER103" || d.Id.StartsWith("CS", StringComparison.Ordinal));
        return errors;
    }

    private static string Show(List<Diagnostic> errors) => string.Join('\n', errors.Select(d => $"{d.Id}: {d.GetMessage(CultureInfo.InvariantCulture)}"));

    /// <summary>The kinds of the premises the prover makes while it lowers every method and accessor of the program.</summary>
    private static HashSet<string> PremiseKindsOf(string source)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(source, "Premises364", buildProperties: null, generators: null, extraReferences: null);
        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("Premises364.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var syntax in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var method = (IMethodSymbol)model.GetDeclaredSymbol(syntax)!;
            if (!VerifiableSymbolHelpers.IsProved(method) || model.GetOperation(syntax) is not IMethodBodyOperation body)
            {
                continue;
            }

            var lowerer = new CfgSsaLowerer(compilation, method, trackProofPremises: true);
            lowerer.Lower(ControlFlowGraph.Create(body), ImmutableArray.Create<IOperation>(body));
            kinds.UnionWith(lowerer.Premises.Select(p => p.Kind));
        }

        return kinds;
    }

    private static void AssertSame(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var rows = actual.ToList();
        var missing = expected.Except(rows, StringComparer.Ordinal).ToList();
        var stale = rows.Except(expected, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0 && stale.Count == 0 && new HashSet<string>(rows, StringComparer.Ordinal).Count == rows.Count,
            $"No row: {string.Join(", ", missing)}. Names nothing: {string.Join(", ", stale)}.");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
