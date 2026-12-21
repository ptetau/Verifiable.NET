using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using GalaxyCheck;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Analyzers.Tests.TranslationValidation;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #331 point 3, the symmetry property: Prove(T) is at least Assume(T). A value whose leaf breaks a type rule (a null where
/// the type says not null, a default type alias, a refined value that is not valid, an object that breaks its
/// <c>[Invariant]</c>), nested one to twenty levels deep in boxes, tuples, arrays, lists, dictionaries, sets, <c>Nullable</c>
/// and <c>Result</c>, is refused where it is handed on (VER101 or VER102). A proof at any depth would mean that something is
/// assumed of the leaf that nothing checks.
/// </summary>
public class TypeRuleSymmetryProperties
{
    private const int Iterations = 24;

    internal static string Show(string source, ImmutableArray<Diagnostic> diags) =>
        $"{string.Join('\n', diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]))}\n--- source:\n{source}";

    /// <summary>The refusal of <c>App.Go</c> (VER101 or VER102), or null when it was proved. Fails on a program that does not compile.</summary>
    internal static string? RefusalOfGo(string source)
    {
        var diags = AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            source, extraReferences: null, buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).GetAwaiter().GetResult();
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal)), "does not compile:\n" + Show(source, diags));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" or "VER104");
        var refusal = diags.FirstOrDefault(d =>
            d.Severity == DiagnosticSeverity.Error && (d.Id is "VER101" or "VER102") && d.GetMessage(CultureInfo.InvariantCulture).Contains("App.Go", StringComparison.Ordinal));
        return refusal is null ? null : refusal.Id;
    }

    private static void AssertRefused(TvTypeShape shape)
    {
        var source = TvTypeRuleGenerators.Program(shape, valid: false);
        var refusal = RefusalOfGo(source);
        Assert.True(refusal is not null, $"PROVED an invalid leaf: {shape}\n{source}");
    }

    [Property(Iterations = Iterations, Seed = 36401, ShrinkLimit = 20)]
    public Property InvalidLeaf_AtAnyDepthAndShape_IsRefused() =>
        TvTypeRuleGenerators.Shape().Where(s => !TvTypeRuleGenerators.KnownGap(s)).ForAll(shape =>
            Assert.True(RefusalOfGo(TvTypeRuleGenerators.Program(shape, valid: false)) is not null, $"PROVED an invalid leaf: {shape}"));

    /// <summary>The shape at one depth: every wrapper in turn, rotated by the depth, so each depth sees all of them.</summary>
    private static TvTypeShape Mixed(TvLeaf leaf, int depth)
    {
        var all = Enum.GetValues<TvWrap>().Where(w => !(leaf == TvLeaf.Invariant && w == TvWrap.Set)).ToArray();
        return new TvTypeShape(leaf, Enumerable.Range(0, depth).Select(i => all[(i + depth) % all.Length]).ToList());
    }

    public static TheoryData<int, TvLeaf> EveryDepth()
    {
        var data = new TheoryData<int, TvLeaf>();
        foreach (var leaf in Enum.GetValues<TvLeaf>())
        {
            for (var depth = TvTypeRuleGenerators.MinDepth; depth <= TvTypeRuleGenerators.MaxDepth; depth++)
            {
                data.Add(depth, leaf);
            }
        }

        return data;
    }

    /// <summary>The same check at each depth from 1 to 20 for each leaf, so that no depth depends on the generator's draw.</summary>
    [Theory]
    [MemberData(nameof(EveryDepth))]
    public void InvalidLeaf_AtEachDepth_IsRefused(int depth, TvLeaf leaf) => AssertRefused(Mixed(leaf, depth));

    private static readonly int[] EdgeDepths = [1, 2, 3, 4, 8, 9, 16, 17, 20];

    public static TheoryData<int, TvLeaf, TvWrap> EdgeDepthsOfFieldChains()
    {
        var data = new TheoryData<int, TvLeaf, TvWrap>();
        var cases =
            from wrap in new[] { TvWrap.Box, TvWrap.Tuple, TvWrap.Nullable }
            from leaf in Enum.GetValues<TvLeaf>()
            from depth in EdgeDepths
                // The analyzer's time for nested tuples doubles with each level (6 s at 16, 13 s at 17, over 90 s at 20).
            where wrap != TvWrap.Tuple || depth <= 17
            select (depth, leaf, wrap);
        foreach (var (depth, leaf, wrap) in cases)
        {
            data.Add(depth, leaf, wrap);
        }

        return data;
    }

    /// <summary>
    /// Chains of one field-like wrapper (no collection, so the three-collections limit never answers first) at the depths where
    /// the limits sit: 8 (the non-null walk and VER008), 9, 16 (the prover's assumption walk) and 17.
    /// </summary>
    [Theory]
    [MemberData(nameof(EdgeDepthsOfFieldChains))]
    public void InvalidLeaf_UnderOneKindOfWrapper_AtTheLimitDepths_IsRefused(int depth, TvLeaf leaf, TvWrap wrap) =>
        AssertRefused(TvTypeRuleGenerators.Chain(leaf, wrap, depth));

    /// <summary>The valid twin of a program (boxes only) is proved down to the depth the checks follow, so a refusal above is about the leaf and not about the shape.</summary>
    [Theory]
    [InlineData(TvLeaf.NonNullReference, 1)]
    [InlineData(TvLeaf.NonNullReference, 4)]
    [InlineData(TvLeaf.Invariant, 1)]
    [InlineData(TvLeaf.Invariant, 4)]
    [InlineData(TvLeaf.Alias, 1)]
    [InlineData(TvLeaf.Alias, 4)]
    [InlineData(TvLeaf.NonNullReference, 8)]
    public void ValidLeaf_IsProved(TvLeaf leaf, int depth)
    {
        var source = TvTypeRuleGenerators.Program(TvTypeRuleGenerators.Chain(leaf, TvWrap.Box, depth), valid: true);
        var refusal = RefusalOfGo(source);
        Assert.True(refusal is null, $"refused with {refusal}:\n{source}");
    }
}
