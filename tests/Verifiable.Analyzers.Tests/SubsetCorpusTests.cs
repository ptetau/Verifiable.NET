using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Smt;
using Verifiable.Analyzers.Subset;
using Verifiable.Analyzers.Tests.Soundness;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #368: what the table says against what the gatekeeper and the prover say, over the soundness corpus and the slice
/// plan's programs, both ways. Where they disagree the program is in <see cref="KnownGaps"/> with the cause; the list may
/// only shrink.
/// </summary>
public class SubsetCorpusTests(ITestOutputHelper output)
{
    private sealed record Verdict(IReadOnlyList<SubsetFinding> Table, IReadOnlyList<Diagnostic> Errors);

    private static async Task<Verdict> Decide(string source, IReadOnlyList<CorpusLibrary> libraries)
    {
        Z3SolverRunner.SimulateMissingSolver.Value = true;
        var references = CorpusLibraries.References(libraries);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, null, null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("VER", StringComparison.Ordinal) && d.Id != "VER104").ToList();
        return new Verdict(await Walk(AnalyzerTestHarness.LibraryCompilation(source, "Corpus", null, null, references)), errors);
    }

    // The table's own walk over every method, initializer and constructor the prover would lower.
    private static async Task<IReadOnlyList<SubsetFinding>> Walk(Compilation compilation)
    {
        var tree = compilation.SyntaxTrees.First();
        var model = compilation.GetSemanticModel(tree);
        var findings = new List<SubsetFinding>();
        foreach (var node in (await tree.GetRootAsync()).DescendantNodes())
        {
            var declared = node switch
            {
                BaseMethodDeclarationSyntax or AccessorDeclarationSyntax => model.GetDeclaredSymbol(node),
                ArrowExpressionClauseSyntax { Parent: PropertyDeclarationSyntax or IndexerDeclarationSyntax } =>
                    (model.GetDeclaredSymbol(node.Parent) as IPropertySymbol)?.GetMethod,
                EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } field } => model.GetDeclaredSymbol(field),
                EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => model.GetDeclaredSymbol(property),
                _ => null,
            };
            if (declared is null || !VerifiableSymbolHelpers.IsProved(declared) || model.GetOperation(node) is not { } block ||
                HoleCatalog.ContainsHole([block]))
            {
                continue;
            }

            findings.AddRange(SubsetWalk.Findings([block], declared));
        }

        return findings;
    }

    private static int Line(Location location) => location.GetLineSpan().StartLinePosition.Line;

    private static bool IsNotSupported(Diagnostic d) => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture) is var text &&
        Regex.IsMatch(text, "not supported|not modelled|Unsupported|not checked|does not model|cannot be|not found or unsupported");

    /// <summary>The disagreement about one program, or null when the table and the build agree.</summary>
    private static string? Disagreement(Verdict verdict, bool expectedProved)
    {
        var refusedByBuild = verdict.Errors.Select(d => Line(d.Location)).ToHashSet();
        var tooStrict = verdict.Table.Where(f => !refusedByBuild.Contains(Line(f.Node.GetLocation()))).ToList();
        if (tooStrict.Count > 0)
        {
            return "table refuses, build does not: " + tooStrict[0].Node.Kind().ToString();
        }

        var refusals = verdict.Errors.Where(IsNotSupported).ToList();
        if (expectedProved && refusals.Count == 0 && verdict.Errors.Count > 0)
        {
            return "build refuses a program expected proved: " + verdict.Errors[0].Id;
        }

        var tableLines = verdict.Table.Select(f => Line(f.Node.GetLocation())).ToHashSet();
        var saidByGatekeeper = verdict.Errors.Where(d => d.Id != "VER101" && d.Id != "VER102" && d.Id != "VER103").Select(d => Line(d.Location)).ToHashSet();
        var unknown = refusals.FirstOrDefault(d => !tableLines.Contains(Line(d.Location)) && !saidByGatekeeper.Contains(Line(d.Location)));
        return unknown is null ? null : Cause(unknown.GetMessage(CultureInfo.InvariantCulture));
    }

    /// <summary>Which later slice of #368 the prover's refusal belongs to, read from its message.</summary>
    private static string Cause(string message) => message switch
    {
        _ when Regex.IsMatch(message, "may be null|may be default|no value|not known|has not shown|native", RegexOptions.IgnoreCase) => "flow",
        _ when Regex.IsMatch(message, "framework (member|constructor|method)|LINQ|manifest|System\\.", RegexOptions.IgnoreCase) => "dotnet-member",
        _ when Regex.IsMatch(message, "constant|must be a literal|in range", RegexOptions.IgnoreCase) => "argument",
        _ when Regex.IsMatch(message, "specification|quantifier|lambda|finally|Spec\\.|contract", RegexOptions.IgnoreCase) => "position",
        _ when Regex.IsMatch(message, "Equals|==|constructor|virtual|override|interface|partial|cast|Deconstruct|operator|initializer|\\[Verifiable\\]|record|struct|class|type", RegexOptions.IgnoreCase) => "declaration",
        _ => "shape",
    };

    [Fact]
    public async Task The_table_and_the_build_agree_on_every_corpus_program_but_the_known_gaps()
    {
        var found = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(CorpusProgram.AllRelativePaths(), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (path, _) =>
        {
            var program = CorpusProgram.Load(path);
            var verdict = await Decide(program.Source, program.Libraries);
            if (Disagreement(verdict, program.Expect == Expectation.Proved) is { } cause)
            {
                found[path] = cause;
            }
        });
        foreach (var (name, member, _) in Plan)
        {
            var verdict = await Decide(PlanProgram(member), []);
            if (Disagreement(verdict, expectedProved: false) is { } cause)
            {
                found[name] = cause;
            }
        }

        Check(found);
    }

    private void Check(IReadOnlyDictionary<string, string> found)
    {
        output.WriteLine(string.Join('\n', found.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => "GAP\t" + g.Value + "\t" + g.Key)));
        output.WriteLine(string.Join('\n', found.Values.GroupBy(v => v, StringComparer.Ordinal).Select(g => "CAUSE\t" + g.Key + "\t" + g.Count().ToString(CultureInfo.InvariantCulture))));
        var known = KnownGaps.SelectMany(g => g.Programs.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        var added = found.Keys.Where(k => !known.Contains(k)).Order(StringComparer.Ordinal).ToList();
        var closed = known.Where(k => !found.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();
        Assert.True(added.Count == 0, "New disagreement between the table and the build:\n" + string.Join('\n', added.Select(a => found[a] + "\t" + a)));
        Assert.True(closed.Count == 0, "No longer a gap; take it out of KnownGaps:\n" + string.Join('\n', closed));
    }

    // The slice plan's 13 programs (section 4), with whether the gatekeeper and prover refuse each today.
    private static readonly (string Name, string Member, bool Refused)[] Plan =
    [
        ("plan-01", "public static int F(int n) { for (var i = 0; i < n; i++) { } return 0; }", true),
        ("plan-02", "public static int F(int n) { var i = 0; while (i < n) { Spec.LoopInvariant(i <= n, \"x\"); i++; } return i; }", true),
        ("plan-03", "public static ImmutableArray<int> F(ImmutableArray<int> x) => [.. x];", true),
        ("plan-04", "public static bool F(ImmutableArray<int> x) => x.Any(v => { return v > 0; });", true),
        ("plan-05", "public static double F(ImmutableArray<double> x) => x.Sum();", true),
        ("plan-06", "public static K? F(ImmutableArray<K> x) => x.Max();", true),
        ("plan-07", "public static decimal F(decimal d, int n) => decimal.Round(d, n);", true),
        ("plan-08", "public static bool F(string s, string p) => System.Text.RegularExpressions.Regex.IsMatch(s, p);", true),
        ("plan-09", "public static bool F(E a, E b) => a == b;", true),
        ("plan-10", "public static int F(Shape s) => ((Square)s).Size;", true),
        ("plan-11", "public static int F(I i) => i.Get();", true),
        ("plan-12", "public static int F(ImmutableArray<int> x) { var q = x.Where(v => v > 0); return 0; }", true),
        ("plan-13", "public static int F(ImmutableArray<int> x) { foreach (var v in x) { } return 0; }", true),
    ];

    private static string PlanProgram(string member) => $$"""
                using System.Linq;
        using Verifiable.Contracts;
        [Verifiable] public sealed record K(int V);
        [Verifiable] public sealed record E(int V) { public bool Equals(E? other) => true; public override int GetHashCode() => 0; }
        [Verifiable] public abstract record Shape;
        [Verifiable] public sealed record Square(int Size) : Shape;
        public interface I { int Get(); }
        [Verifiable]
        public static class V
        {
            {{member}}
        }
        """;

    // Cause, then the programs. Take a name out when the two agree on it.
    private static readonly (string Cause, string Programs)[] KnownGaps =
    [
    ];
}
