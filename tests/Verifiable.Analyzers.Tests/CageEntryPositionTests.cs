using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Verifiable.Analyzers.Tests.TranslationValidation;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #333 line 2 and #364 ("derived from <c>Describe</c>", as a check): each position the prover assumes of a value that enters a member
/// is one the cage entry contract demands. A position is a (type, kind) pair: the type of the value the premise is about, and the kind of
/// the premise (<c>NonNullReference</c>, <c>NonDefault</c>, <c>ClosedEnum</c>, <c>TypeAlias</c>, <c>TypeInvariant</c>). The prover's side is
/// recorded by <see cref="CfgSsaLowerer.AssumedPositionRecorder"/> while it lowers a member. The contract's side is <c>CageEntryContract.Describe</c>,
/// walked here to the depth <c>VER008</c> and the run-time entry guard follow: a position is demanded when the walk reaches it, and it is
/// kept by construction when it is a part of a value whose type only checked code makes (<c>IsEnforcedByConstruction</c>), so no caller
/// can break it. A position that is assumed and neither demanded nor kept by construction is a gap: something is assumed of a value that
/// nothing checks where it comes in (#402 is one: a tuple nested past the 8 levels the contract walks, the prover assumes 16).
/// </summary>
public class CageEntryPositionTests
{
    /// <summary>The depth to which the contract walks a value (<c>CageEntryContract</c>'s <c>MaxDepth</c>); a kind-set check below pins it.</summary>
    private const int ContractDepth = 8;

    private const int WalkLimit = 24;

    private static readonly CageEntrySettings Plain = new(ClosedEnums: false, NonDefaultArrays: false);

    private static readonly CageEntrySettings Closed = new(ClosedEnums: true, NonDefaultArrays: true);

    private static readonly CageEntrySettings[] SettingsOfBothBuilds = [Plain, Closed];

    /// <summary>The kinds a position can have: the entry facts of the ledger that belong to a place in a value (a <c>Spec.Requires</c> does not).</summary>
    private static readonly HashSet<string> PositionKinds = PremiseLedger.EntryFactRows
        .Where(r => r.EntryFact != CageEntryFact.Requires)
        .Select(r => r.Name)
        .ToHashSet(StringComparer.Ordinal);

    private static string KindOf(CageEntryFact fact) => PremiseLedger.EntryFactRows.First(r => r.EntryFact == fact).Name;

    private sealed record Position(string Type, string Kind)
    {
        public override string ToString() => $"({Type}, {Kind})";
    }

    /// <summary>What the contract says about the values that enter one member.</summary>
    private sealed class Demand(CageEntrySettings settings)
    {
        private readonly HashSet<ITypeSymbol> _visiting = [with(SymbolEqualityComparer.IncludeNullability)];

        public HashSet<Position> Demanded { get; } = [];

        public HashSet<Position> KeptByConstruction { get; } = [];

        private void Add(CageEntryFact fact, ITypeSymbol type, int depth, bool keptByConstruction)
        {
            var position = new Position(CfgSsaLowerer.AssumedPositionRecorder.KeyOf(type), KindOf(fact));
            if (keptByConstruction)
            {
                KeptByConstruction.Add(position);
            }
            else if (depth <= ContractDepth)
            {
                Demanded.Add(position);
            }
        }

        public void Value(ITypeSymbol type, ITypeSymbol declared, bool allowsNull, int depth, bool keptByConstruction)
        {
            if (depth > WalkLimit || !_visiting.Add(type))
            {
                return;
            }

            try
            {
                if (!allowsNull && CageEntryContract.IsNonNull(type, declared))
                {
                    Add(CageEntryFact.NonNull, type, depth, keptByConstruction);
                }

                var shape = CageEntryContract.Describe(type, settings);
                Shape(type, shape, depth, keptByConstruction || (shape.KeptByConstructionApplies && CageEntryContract.IsEnforcedByConstruction(type, settings)));
            }
            finally
            {
                _visiting.Remove(type);
            }
        }

        private void Shape(ITypeSymbol type, ValueShape shape, int depth, bool keptByConstruction)
        {
            foreach (var fact in shape.Own)
            {
                Add(fact, type, depth, keptByConstruction);
            }

            foreach (var part in shape.Parts)
            {
                if (part.NonDefaultMember)
                {
                    Add(CageEntryFact.NonDefaultArray, type, depth, keptByConstruction);
                }

                Value(part.Type, part.Declared, part.AllowsNull, depth + 1, keptByConstruction);
            }
        }

        /// <summary>The parameters and the receiver of <paramref name="method"/>, the way <c>ParameterFacts</c> and <c>ReceiverFacts</c> take them.</summary>
        public void Member(IMethodSymbol method)
        {
            foreach (var parameter in method.Parameters.Where(p => p.RefKind != RefKind.Out))
            {
                Value(parameter.Type, parameter.OriginalDefinition.Type, CageEntryContract.AllowsNull(parameter), 0, keptByConstruction: false);
                if (!settings.NonDefaultArrays && VerifiableSymbolHelpers.IsNonDefaultParameter(parameter, globalNonDefault: false))
                {
                    Add(CageEntryFact.NonDefaultArray, parameter.Type, 0, keptByConstruction: false);
                }
            }

            if (!method.IsStatic && method.ContainingType is { } receiver)
            {
                // The receiver is not null when the member runs, so its own NonNull is not a gap.
                KeptByConstruction.Add(new Position(CfgSsaLowerer.AssumedPositionRecorder.KeyOf(receiver), KindOf(CageEntryFact.NonNull)));
                var shape = CageEntryContract.Describe(receiver, settings);
                Shape(receiver, shape, 0, CageEntryContract.IsEnforcedByConstruction(receiver, settings));
            }
        }
    }

    private sealed record Observation(string Member, CageEntrySettings Settings, HashSet<Position> Assumed, Demand Contract, ImmutableArray<string> Errors);

    /// <summary>Lowers <paramref name="method"/> once for each build setting, records what the prover assumes, and walks the contract.</summary>
    private static List<Observation> Observe(Compilation compilation, SemanticModel model, MethodDeclarationSyntax syntax)
    {
        var method = (IMethodSymbol)model.GetDeclaredSymbol(syntax)!;
        var result = new List<Observation>();
        if (!VerifiableSymbolHelpers.IsProved(method) || model.GetOperation(syntax) is not IMethodBodyOperation body)
        {
            return result;
        }

        foreach (var settings in SettingsOfBothBuilds)
        {
            var recorder = new CfgSsaLowerer.AssumedPositionRecorder();
            var lowerer = new CfgSsaLowerer(compilation, method, closedEnums: settings.ClosedEnums, nonDefaultImmutableArrays: settings.NonDefaultArrays) { PositionRecorder = recorder };
            var outcome = lowerer.Lower(ControlFlowGraph.Create(body), ImmutableArray.Create<IOperation>(body));
            var assumed = recorder.Positions.Where(p => PositionKinds.Contains(p.Kind)).Select(p => new Position(p.Type, p.Kind)).ToHashSet();
            var demand = new Demand(settings);
            demand.Member(method);
            result.Add(new Observation(method.ContainingType.Name + "." + method.Name, settings, assumed, demand, [.. outcome.Errors.Select(e => e.Error)]));
        }

        return result;
    }

    private static string Show(IEnumerable<Position> positions) => string.Join(", ", positions.Select(p => p.ToString()).Order(StringComparer.Ordinal));

    /// <summary>The assumed positions that the contract neither demands nor keeps by construction.</summary>
    private static List<Position> Gaps(Observation o) =>
        o.Assumed.Where(p => !o.Contract.Demanded.Contains(p) && !o.Contract.KeptByConstruction.Contains(p)).OrderBy(p => p.ToString(), StringComparer.Ordinal).ToList();

    // ---- 1. The corpus of the cage entry contract ------------------------------------------------------------------

    private static (Compilation Compilation, List<Observation> Observations) ObserveCorpus()
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(CageEntryContractTests.Corpus, "CageCorpus", buildProperties: null, generators: null, extraReferences: null);
        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("CageCorpus.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var all = new List<Observation>();
        foreach (var syntax in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            all.AddRange(Observe(compilation, model, syntax));
        }

        return (compilation, all);
    }

    /// <summary>
    /// For every proved member of the cage corpus, in both builds (closed enums and non-default arrays on and off): each (type, kind) the
    /// prover assumes of an entering value is demanded by the contract or kept by construction.
    /// </summary>
    [Fact]
    public void EveryPositionTheProverAssumes_InTheCorpus_IsDemandedByTheContract()
    {
        var (_, observations) = ObserveCorpus();
        Assert.True(observations.Count >= 18, "only " + observations.Count.ToString(CultureInfo.InvariantCulture) + " lowerings");
        Assert.True(observations.TrueForAll(o => o.Errors.IsEmpty), string.Join("; ", observations.SelectMany(o => o.Errors)));
        var gaps = observations.Select(o => (o.Member, Gaps: Gaps(o))).Where(g => g.Gaps.Count > 0).ToList();
        Assert.True(gaps.Count == 0, "Assumed by the prover, not demanded by the contract: " + string.Join("; ", gaps.Select(g => g.Member + " " + Show(g.Gaps))));
    }

    /// <summary>The corpus reaches every kind of position, so the check above is not vacuous, and the walk of this test names the kinds of <c>ParameterFacts</c> and <c>ReceiverFacts</c>.</summary>
    [Fact]
    public void TheCorpus_ReachesEveryKindOfPosition_AndTheContractWalkMatchesParameterFacts()
    {
        var (compilation, observations) = ObserveCorpus();
        var seen = observations.SelectMany(o => o.Assumed).Select(p => p.Kind).ToHashSet(StringComparer.Ordinal);
        var unseen = PositionKinds.Where(k => !seen.Contains(k)).ToList();
        Assert.True(unseen.Count == 0, "Kinds of position the corpus never has the prover assume: " + string.Join(", ", unseen));

        var tree = compilation.SyntaxTrees.First(t => t.FilePath.EndsWith("CageCorpus.cs", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var checkedMembers = 0;
        foreach (var syntax in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var method = (IMethodSymbol)model.GetDeclaredSymbol(syntax)!;
            if (!VerifiableSymbolHelpers.IsProved(method))
            {
                continue;
            }

            foreach (var settings in SettingsOfBothBuilds)
            {
                var demand = new Demand(settings);
                demand.Member(method);
                var walked = demand.Demanded.Select(p => p.Kind).ToHashSet(StringComparer.Ordinal);
                var facts = method.Parameters.SelectMany(p => CageEntryContract.ParameterFacts(p, settings))
                    .Concat(method.IsStatic ? [] : CageEntryContract.ReceiverFacts(method.ContainingType, settings))
                    .Select(f => KindOf(f.Fact))
                    .ToHashSet(StringComparer.Ordinal);
                Assert.True(walked.SetEquals(facts), $"{method.ContainingType.Name}.{method.Name} ({settings}): this walk demands [{string.Join(", ", walked.Order(StringComparer.Ordinal))}], ParameterFacts and ReceiverFacts [{string.Join(", ", facts.Order(StringComparer.Ordinal))}]");
                checkedMembers++;
            }
        }

        Assert.True(checkedMembers >= 18, "only " + checkedMembers.ToString(CultureInfo.InvariantCulture) + " members");
    }

    // ---- 2. Types nested to depth 12 -------------------------------------------------------------------------------

    private static Observation ObserveTake(TvTypeShape shape, CageEntrySettings settings)
    {
        var source = TvTypeRuleGenerators.Program(shape, valid: true);
        var compilation = AnalyzerTestHarness.LibraryCompilation(source, "Nested", buildProperties: null, generators: null, extraReferences: null);
        var tree = compilation.SyntaxTrees.First(t => !t.FilePath.Contains("Generated", StringComparison.Ordinal));
        var model = compilation.GetSemanticModel(tree);
        var take = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First(m => string.Equals(m.Identifier.ValueText, "Take", StringComparison.Ordinal));
        return Observe(compilation, model, take).First(o => o.Settings == settings);
    }

    private static string LeafKind(TvLeaf leaf) => leaf switch
    {
        TvLeaf.NonNullReference => "NonNullReference",
        TvLeaf.Alias => "TypeAlias",
        _ => "TypeInvariant",
    };

    private static string LeafTypeKey(TvLeaf leaf) => leaf switch
    {
        TvLeaf.NonNullReference => "global::Square",
        TvLeaf.Alias => "global::PosInt",
        _ => "global::Account",
    };

    private static void AssertNested(TvTypeShape shape)
    {
        var o = ObserveTake(shape, Plain);
        Assert.True(o.Errors.IsEmpty, $"{shape}: {string.Join("; ", o.Errors)}");
        var gaps = Gaps(o);
        Assert.True(gaps.Count == 0, $"{shape}: assumed by the prover, not demanded by the contract: {Show(gaps)}");

        // The leaf is where the walk ends: the contract demands it (or keeps it by construction) down to its depth. Where every wrapper is a
        // field of a record or a struct (the prover assumes a collection's items only where one is read), the prover must assume it too: a
        // recorder that misses a position, or a prover that stops short of the contract, is red here.
        var leaf = new Position(LeafTypeKey(shape.Leaf), LeafKind(shape.Leaf));
        if (shape.Depth <= ContractDepth)
        {
            Assert.True(o.Contract.Demanded.Contains(leaf) || o.Contract.KeptByConstruction.Contains(leaf), $"{shape}: the contract does not cover its own leaf {leaf}; demanded: {Show(o.Contract.Demanded)}; by construction: {Show(o.Contract.KeptByConstruction)}");
            if (shape.Wraps.All(w => w is TvWrap.Box or TvWrap.Tuple))
            {
                Assert.True(o.Assumed.Contains(leaf), $"{shape}: the prover does not assume the leaf {leaf}; assumed: {Show(o.Assumed)}");
            }
        }
    }

    /// <summary>The wrappers whose parts the contract walks one by one, nested 1 to 12 deep with each leaf (a tuple only to the 8 levels the contract walks).</summary>
    public static TheoryData<TvLeaf, TvWrap, int> Chains()
    {
        var data = new TheoryData<TvLeaf, TvWrap, int>();
        foreach (var leaf in Enum.GetValues<TvLeaf>())
        {
            foreach (var wrap in new[] { TvWrap.Box, TvWrap.Nullable, TvWrap.Tuple, TvWrap.Result })
            {
                foreach (var depth in new[] { 1, 2, 3, 5, 8, 9, 12 })
                {
                    if (wrap == TvWrap.Tuple && depth > ContractDepth)
                    {
                        continue;
                    }

                    data.Add(leaf, wrap, depth);
                }
            }

            foreach (var wrap in new[] { TvWrap.List, TvWrap.Dictionary, TvWrap.Set })
            {
                data.Add(leaf, wrap, 1);
                data.Add(leaf, wrap, 2);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Chains))]
    public void EveryPositionTheProverAssumes_InAChainOfOneWrapper_IsDemandedByTheContract(TvLeaf leaf, TvWrap wrap, int depth) =>
        AssertNested(TvTypeRuleGenerators.Chain(leaf, wrap, depth));

    public static TheoryData<TvLeaf, int> MixedDepths()
    {
        var data = new TheoryData<TvLeaf, int>();
        foreach (var leaf in Enum.GetValues<TvLeaf>())
        {
            for (var depth = TvTypeRuleGenerators.MinDepth; depth <= 12; depth++)
            {
                data.Add(leaf, depth);
            }
        }

        return data;
    }

    /// <summary>The shapes of <c>TypeRuleSymmetryProperties</c>: every wrapper in turn, at each depth from 1 to 12.</summary>
    [Theory]
    [MemberData(nameof(MixedDepths))]
    public void EveryPositionTheProverAssumes_InMixedWrappers_IsDemandedByTheContract(TvLeaf leaf, int depth)
    {
        var wraps = Enum.GetValues<TvWrap>().Where(w => !(leaf == TvLeaf.Invariant && w == TvWrap.Set)).ToArray();
        var shape = new TvTypeShape(leaf, Enumerable.Range(0, depth).Select(i => wraps[(i + depth) % wraps.Length]).ToList());
        AssertNested(shape);
    }

    // ---- 3. The depth of the contract's walk, and the gap that is known -----------------------------------------------

    private static bool ContractNamesTheLeafOfATuple(int depth)
    {
        var shape = TvTypeRuleGenerators.Chain(TvLeaf.NonNullReference, TvWrap.Tuple, depth);
        var compilation = AnalyzerTestHarness.LibraryCompilation(TvTypeRuleGenerators.Program(shape, valid: true), "Pinned", buildProperties: null, generators: null, extraReferences: null);
        var take = compilation.GetTypeByMetadataName("Lib")!.GetMembers("Take").OfType<IMethodSymbol>().Single();
        var path = string.Join('.', Enumerable.Repeat("Item1", depth));
        return CageEntryContract.ParameterFacts(take.Parameters[0], Plain)
            .Exists(f => f.Fact == CageEntryFact.NonNull && f.Statement.Contains("." + path + "`", StringComparison.Ordinal));
    }

    /// <summary>
    /// Pins <see cref="ContractDepth"/> to the walk <c>ParameterFacts</c> really makes: it names a tuple's leaf at 8 levels and not at 9. Without
    /// this the demanded set above could drift from the contract (a mutation of the contract's depth must be red).
    /// </summary>
    [Fact]
    public void TheContractWalk_StopsAtTheDepthThisTestAssumes()
    {
        Assert.True(ContractNamesTheLeafOfATuple(ContractDepth), "ParameterFacts no longer names a leaf " + ContractDepth.ToString(CultureInfo.InvariantCulture) + " tuples deep");
        Assert.False(ContractNamesTheLeafOfATuple(ContractDepth + 1), "ParameterFacts now follows a tuple past " + ContractDepth.ToString(CultureInfo.InvariantCulture) + " levels: raise ContractDepth");
    }

    public static TheoryData<int> TuplesPastTheContract()
    {
        var data = new TheoryData<int>();
        foreach (var depth in new[] { ContractDepth + 1, ContractDepth + 4 })
        {
            data.Add(depth);
        }

        return data;
    }

    /// <summary>
    /// #402, as this test sees it: a tuple nested past the 8 levels the contract walks still has its leaf assumed (the prover goes to 16),
    /// and nothing demands or keeps it. When this fails, #402 is fixed (one side moved): add these depths to
    /// <see cref="Chains"/> and delete this test. (<c>TypeRuleSymmetryProperties</c> holds the run-time witness; a <c>Result</c>'s payload,
    /// #403, is "kept by construction" in the contract's own claim, which this test takes as given: the witness is
    /// <c>ResultPayload_IsStillNotCheckedAtEntry_see403</c> there.)
    /// </summary>
    [Theory]
    [MemberData(nameof(TuplesPastTheContract))]
    public void TupleNestedPastEight_IsStillAssumedButNotDemanded_see402(int depth)
    {
        var o = ObserveTake(TvTypeRuleGenerators.Chain(TvLeaf.NonNullReference, TvWrap.Tuple, depth), Plain);
        var gaps = Gaps(o);
        Assert.True(gaps.Count > 0, "#402 looks fixed: move this depth to Chains and delete this test. Assumed: " + Show(o.Assumed));
    }
}
