using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The premise ledger (#364, slice S1): every premise the prover sends to Z3 has a kind, every kind has one row with one justification, and
/// the cage entry contract's lists are views of the rows. The kinds in the source are the ones the lowerer passes to <c>AddAssertion</c>; a kind
/// that has no row, a row that no source uses, and a kind that is not a literal all fail.
/// </summary>
public class PremiseLedgerTests
{
    /// <summary>The (kind, fact) pairs of <c>CageEntryContract.AssumptionKinds</c>: the 33 from before it became a view of the ledger, and <c>SameResult</c> (decision 0017).</summary>
    private static readonly (string Kind, string? Fact)[] OldAssumptionKinds =
    [
        ("Requires", "Requires"), ("NonNullReference", "NonNull"), ("NonDefault", "NonDefaultArray"), ("ClosedEnum", "ClosedEnum"),
        ("TypeAlias", "TypeRule"), ("TypeInvariant", "Invariant"),
        ("TypeRange", null), ("EnumRange", null), ("CollectionAxiom", null), ("SpanAxiom", null), ("StringAxiom", null), ("IndexRange", null), ("CalendarAxiom", null),
        ("DecimalRound", null), ("DecimalRounding", null), ("IntegerRounding", null), ("SsaBinding", null), ("HelperBody", null), ("CalleeEnsures", null), ("SameResult", null),
        ("FormatAxiom", null), ("LinqCountAxiom", null), ("SumUnfolding", null), ("SumCongruence", null), ("BitVecLink", null), ("FloatMathFact", null),
        ("SqrtFact", null), ("GenericClampFact", null), ("FloatRemainder", null), ("ParseAxiom", null), ("DecimalRange", null), ("GuidRange", null),
        ("NonNullCtor", null), ("TypeParameterValue", null),
    ];

    /// <summary>The typed entry points of <c>CfgSsaLowerer.Premises.cs</c> (#364): each takes the kind as its second argument.</summary>
    private static readonly string[] EntryPoints =
    [
        "AssumeEntryFact", "AssumeConstruction", "AssumeCalleeGuarantee", "AssumeDefinition", "AssumeDomain", "AssumeModelled", "AssumeQuery",
    ];

    /// <summary>The second argument of each call of a premise entry point in the lowerer's files: the <c>PremiseKind</c> member it names, or null where it is not one.</summary>
    private static List<(string File, int Line, string? Kind)> KindsInSource()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "Verifiable.Analyzers", "Smt");
        var found = new List<(string, int, string?)>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
            foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is not IdentifierNameSyntax name || !EntryPoints.Contains(name.Identifier.ValueText, StringComparer.Ordinal))
                {
                    continue;
                }

                var kind = call.ArgumentList.Arguments.Count > 1 &&
                    call.ArgumentList.Arguments[1].Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: nameof(PremiseKind) } } member
                    ? member.Name.Identifier.ValueText
                    : null;
                found.Add((Path.GetFileName(path), call.GetLocation().GetLineSpan().StartLinePosition.Line + 1, kind));
            }
        }

        return found;
    }

    [Fact]
    public void EveryKind_TheLowererPasses_HasARow()
    {
        var sites = KindsInSource();
        Assert.True(sites.Count >= 130, "only " + sites.Count.ToString(CultureInfo.InvariantCulture) + " premise entry point calls found");

        var notLiteral = sites.Where(s => s.Kind is null).Select(s => $"{s.File}:{s.Line.ToString(CultureInfo.InvariantCulture)}").ToList();
        Assert.True(notLiteral.Count == 0, "premise entry point calls whose kind is not a PremiseKind member: " + string.Join(", ", notLiteral));

        var unlisted = sites.Where(s => !PremiseLedger.TryGet(s.Kind!, out _)).Select(s => $"{s.Kind} ({s.File}:{s.Line.ToString(CultureInfo.InvariantCulture)})").ToList();
        Assert.True(unlisted.Count == 0, "Kinds with no row in PremiseLedger: " + string.Join(", ", unlisted));
    }

    [Fact]
    public void EveryRow_IsUsedBySomeAddAssertion()
    {
        var used = KindsInSource().Select(s => s.Kind).ToHashSet(StringComparer.Ordinal);
        var stale = PremiseLedger.Rows.Where(r => !used.Contains(r.Name)).Select(r => r.Name).ToList();
        Assert.True(stale.Count == 0, "Rows no premise entry point call uses: " + string.Join(", ", stale));
    }

    [Fact]
    public void TheKindsEnum_AndTheRows_AreTheSameSet()
    {
        var kinds = Enum.GetValues<PremiseKind>().Order().ToList();
        Assert.Equal(kinds, PremiseLedger.Rows.Select(r => r.Kind).Order().ToList());
    }

    [Fact]
    public void EveryRow_HasAReason_AndEntryFieldsOnlyWhereTheyBelong()
    {
        foreach (var row in PremiseLedger.Rows)
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Reason), $"{row.Kind} has no reason.");
            var isEntryFact = row.Justification == Justification.EntryFact;
            Assert.True(isEntryFact == row.EntryFact.HasValue, $"{row.Kind}: EntryFact is set exactly for the EntryFact justification.");
            Assert.True(isEntryFact == row.RuntimeCheck.HasValue, $"{row.Kind}: RuntimeCheck is set exactly for the EntryFact justification.");
            Assert.True(row.MixedWith != row.Justification, $"{row.Kind}: MixedWith names its own justification.");
        }
    }

    /// <summary>Owner decision Q2 of #364: a <c>TypeDomain</c> or <c>Modelled</c> fact names the translation-validation class that backs it, and the class exists.</summary>
    [Fact]
    public void ATypeDomainOrModelledRow_NamesATestClassThatExists()
    {
        var classes = typeof(PremiseLedgerTests).Assembly.GetTypes().Where(t => t.IsClass && t.IsPublic).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in PremiseLedger.Rows)
        {
            var needsBacking = row.Justification is Justification.TypeDomain or Justification.Modelled;
            Assert.True(needsBacking == (row.BackingTest is not null), $"{row.Kind}: BackingTest is set exactly for TypeDomain and Modelled rows.");
            if (row.BackingTest is not null)
            {
                Assert.True(classes.Contains(row.BackingTest), $"{row.Kind} names the test class {row.BackingTest}, which does not exist.");
            }
        }
    }

    /// <summary>One row for each entry fact, and each one has a VER008 case, a run-time check and (where it is an entry guard) a run-time scenario.</summary>
    [Fact]
    public void EveryCageEntryFact_HasOneRow_AndAVer008Case_AndARuntimeCheck()
    {
        var ver008Cases = CageEntryContractTests.Facts().Select(d => (string)d[0]).ToHashSet(StringComparer.Ordinal);
        var scenarios = RuntimeEntryGuardTests.Scenarios.Keys.Select(k => k.ToString()).ToHashSet(StringComparer.Ordinal);
        foreach (var fact in Enum.GetValues<CageEntryFact>())
        {
            var rows = PremiseLedger.EntryFactRows.Where(r => r.EntryFact == fact).ToList();
            Assert.True(rows.Count == 1, $"{fact} has {rows.Count.ToString(CultureInfo.InvariantCulture)} ledger rows; it needs exactly one.");
            var name = fact.ToString();
            Assert.True(ver008Cases.Contains(name), $"{fact} has no VER008 case in CageEntryContractTests.Facts.");
            var check = CageEntryContract.RuntimeCheckOf(fact);
            Assert.True(check.HasValue, $"{fact} has no run-time check.");
            if (check == RuntimeEntryCheck.EntryGuard)
            {
                Assert.True(scenarios.Contains(name), $"{fact} is checked by the entry guard, and RuntimeEntryGuardTests has no scenario for it.");
            }
        }
    }

    /// <summary>The six (entry fact, run-time check) pairs of the old <c>RuntimeCheckOf</c> switch.</summary>
    private static readonly (CageEntryFact Fact, RuntimeEntryCheck Check)[] OldRuntimeChecks =
    [
        (CageEntryFact.Requires, RuntimeEntryCheck.SpecRequiresCall), (CageEntryFact.NonNull, RuntimeEntryCheck.EntryGuard),
        (CageEntryFact.NonDefaultArray, RuntimeEntryCheck.EntryGuard), (CageEntryFact.ClosedEnum, RuntimeEntryCheck.EntryGuard),
        (CageEntryFact.TypeRule, RuntimeEntryCheck.EntryGuard), (CageEntryFact.Invariant, RuntimeEntryCheck.EntryGuard),
    ];

    /// <summary>The old list of pairs is gone from the source; the derived dictionary must still be exactly it.</summary>
    [Fact]
    public void TheDerivedAssumptionKinds_AreTheListedPairs()
    {
        var derived = CageEntryContract.AssumptionKinds
            .Select(p => (p.Key, p.Value?.ToString()))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToList();
        var old = OldAssumptionKinds.OrderBy(p => p.Kind, StringComparer.Ordinal).ToList();
        Assert.Equal(34, old.Count);
        Assert.Equal(old, derived);
    }

    /// <summary>Each entry fact keeps its old run-time check, and no other row has one.</summary>
    [Fact]
    public void TheRuntimeChecks_AreTheOldSixPairs_AndNoOtherRowHasOne()
    {
        var derived = Enum.GetValues<CageEntryFact>().Select(f => (f, CageEntryContract.RuntimeCheckOf(f))).ToList();
        Assert.Equal(OldRuntimeChecks.Select(p => (p.Fact, (RuntimeEntryCheck?)p.Check)).ToList(), derived);
        Assert.All(PremiseLedger.Rows.Where(r => r.Justification != Justification.EntryFact), r => Assert.Null(r.RuntimeCheck));
    }

    /// <summary>A kind with no row is refused by <c>AddAssertion</c> (<c>VER101</c>), outside an entry assumption as well.</summary>
    [Fact]
    public void AddAssertion_RefusesAKindWithNoRow()
    {
        const string Source = """
            using Verifiable.Contracts;
            namespace Ledger;
            [Verifiable]
            public static class Probe
            {
                public static int Id(int x) => x;
            }
            """;
        var compilation = AnalyzerTestHarness.LibraryCompilation(Source, "Ledger", buildProperties: null, generators: null, extraReferences: null);
        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("Ledger.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var syntax = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var method = model.GetDeclaredSymbol(syntax)!;
        var lowerer = new CfgSsaLowerer(compilation, method);

        var add = typeof(CfgSsaLowerer).GetMethod("AddAssertion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var errors = (System.Collections.IList)typeof(CfgSsaLowerer).GetField("_errors", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(lowerer)!;
        add.Invoke(lowerer, ["true", nameof(PremiseKind.TypeRange), "known", Location.None, null, null]);
        Assert.Empty(errors);
        add.Invoke(lowerer, ["true", "NotAKind", "unknown", Location.None, null, null]);
        Assert.Single(errors);
        Assert.Contains("PremiseLedger", errors[0]!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>An entry point refuses (<c>VER101</c>) a kind whose ledger row does not give it that justification; a mixed kind and a kept-by-construction entry fact are allowed.</summary>
    [Fact]
    public void EntryPoint_RefusesAKindWithAnotherJustification()
    {
        const string Source = """
            using Verifiable.Contracts;
            namespace Ledger;
            [Verifiable]
            public static class Probe
            {
                public static int Id(int x) => x;
            }
            """;
        var compilation = AnalyzerTestHarness.LibraryCompilation(Source, "Ledger", buildProperties: null, generators: null, extraReferences: null);
        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("Ledger.cs", StringComparison.Ordinal));
        var method = compilation.GetSemanticModel(tree).GetDeclaredSymbol(tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single())!;
        var lowerer = new CfgSsaLowerer(compilation, method);
        var errors = (System.Collections.IList)typeof(CfgSsaLowerer).GetField("_errors", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(lowerer)!;
        void Call(string entryPoint, PremiseKind kind) =>
            typeof(CfgSsaLowerer).GetMethod(entryPoint, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(lowerer, ["true", kind, "label", Location.None, null, null]);

        Call("AssumeDomain", PremiseKind.TypeRange);
        Call("AssumeDomain", PremiseKind.StringAxiom);
        Call("AssumeModelled", PremiseKind.StringAxiom);
        Call("AssumeEntryFact", PremiseKind.NonNullReference);
        Call("AssumeModelled", PremiseKind.NonNullReference);
        Call("AssumeConstruction", PremiseKind.NonDefault);
        Call("AssumeCalleeGuarantee", PremiseKind.CalleeEnsures);
        Call("AssumeDefinition", PremiseKind.SsaBinding);
        Call("AssumeQuery", PremiseKind.QueryAssumption);
        Assert.Empty(errors);

        Call("AssumeDomain", PremiseKind.SqrtFact);
        Call("AssumeModelled", PremiseKind.TypeRange);
        Call("AssumeEntryFact", PremiseKind.CalleeEnsures);
        Call("AssumeConstruction", PremiseKind.CalendarAxiom);
        Assert.Equal(4, errors.Count);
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
