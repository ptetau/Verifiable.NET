using System;
using System.Collections.Generic;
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
/// the type says not null, a default type alias, an object that breaks its <c>[Invariant]</c>), nested one to twenty levels deep
/// in boxes, tuples, lists, dictionaries, sets, <c>Nullable</c> and <c>Result</c>, is refused where it is handed on
/// (VER101 or VER102), and by VER008 where code that is not proved passes it into proved code. A proof at any depth would mean
/// that something is assumed of the leaf that nothing checks. Three groups: values built by proved code (the prover's
/// value-rules walk, depth 16), values handed from one proved method to another with a leaf that may be null (the non-null
/// walk, depth 8; the value is not built by a constructor, so only the hand-off decides), and values passed in by code that
/// is not proved (the entry check, depth 8). The inverted tests at the end hold the gaps that are known: each fails when its
/// issue is fixed, and is then deleted together with the shape it keeps out.
/// </summary>
public class TypeRuleSymmetryProperties
{
    private const int Iterations = 24;

    private sealed record Refusal(string Id, string Text);

    private static List<Refusal> Errors(string source, bool shell)
    {
        var diags = shell
            ? AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer()).GetAwaiter().GetResult()
            : AnalyzerTestHarness.AnalyzeWithReferencesAsync(
                source, extraReferences: null, buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).GetAwaiter().GetResult();
        var shown = Show(source, diags);
        Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal)), "does not compile:\n" + shown);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("VER", StringComparison.Ordinal))
            .Select(d => new Refusal(d.Id, d.GetMessage(CultureInfo.InvariantCulture))).ToList();
    }

    private static string Show(string source, ImmutableArray<Diagnostic> diags) =>
        $"{string.Join('\n', diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id.StartsWith("VER", StringComparison.Ordinal)).Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]))}\n--- source:\n{source}";

    private static bool About(Refusal r, string method) =>
        r.Text.StartsWith(method + " ", StringComparison.Ordinal) || r.Text.Contains($" {method} ", StringComparison.Ordinal) ||
        r.Text.Contains($" {method}:", StringComparison.Ordinal) || r.Text.Contains($" {method}.", StringComparison.Ordinal);

    private static string LeafWord(TvLeaf leaf) => leaf switch
    {
        TvLeaf.NonNullReference => "null",
        TvLeaf.Alias => "PosInt",
        _ => "Account",
    };

    /// <summary>A refusal that names the leaf's rule (VER102), or says that the value nests too deep to be followed (VER101).</summary>
    private static bool IsLeafRefusal(Refusal r, TvLeaf leaf) =>
        (string.Equals(r.Id, "VER102", StringComparison.Ordinal) && r.Text.Contains(LeafWord(leaf), StringComparison.Ordinal)) ||
        (string.Equals(r.Id, "VER101", StringComparison.Ordinal) && r.Text.Contains("deep", StringComparison.Ordinal));

    // ---- 1. Values built by proved code -----------------------------------------------------------------------

    private static bool BuiltValueIsRefused(TvTypeShape shape, out string why)
    {
        var source = TvTypeRuleGenerators.Program(shape, valid: false);
        var errors = Errors(source, shell: false);
        why = $"PROVED an invalid leaf (or refused for another reason): {shape}\n{string.Join('\n', errors.Select(e => e.Id + " " + e.Text))}\n{source}";
        return errors.Exists(r => About(r, "App.Go") && IsLeafRefusal(r, shape.Leaf));
    }

    private static void AssertBuiltValueRefused(TvTypeShape shape) => Assert.True(BuiltValueIsRefused(shape, out var why), why);

    [Property(Iterations = Iterations, Seed = 36401, ShrinkLimit = 20)]
    public Property InvalidLeaf_AtAnyDepthAndShape_IsRefused() =>
        TvTypeRuleGenerators.Shape().Where(s => !TvTypeRuleGenerators.KnownGap(s)).ForAll(shape =>
            Assert.True(BuiltValueIsRefused(shape, out var why), why));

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
    public void InvalidLeaf_AtEachDepth_IsRefused(int depth, TvLeaf leaf) => AssertBuiltValueRefused(Mixed(leaf, depth));

    private static readonly int[] EdgeDepths = [1, 2, 3, 4, 8, 9, 16, 17, 20];

    public static TheoryData<int, TvLeaf, TvWrap> EdgeDepthsOfFieldChains()
    {
        var data = new TheoryData<int, TvLeaf, TvWrap>();
        var cases =
            from wrap in new[] { TvWrap.Box, TvWrap.Tuple, TvWrap.Nullable }
            from leaf in Enum.GetValues<TvLeaf>()
            from depth in EdgeDepths
                // The analyzer's time for nested tuples doubles with each level (#404).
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
    /// the limits sit: 8 (the non-null walk and VER008), 9, 16 (the prover's assumption walk) and 17. Guards the 16-level cap of
    /// the value-rules walk (<c>EmitValueInvariantObligations</c>).
    /// </summary>
    [Theory]
    [MemberData(nameof(EdgeDepthsOfFieldChains))]
    public void InvalidLeaf_UnderOneKindOfWrapper_AtTheLimitDepths_IsRefused(int depth, TvLeaf leaf, TvWrap wrap) =>
        AssertBuiltValueRefused(TvTypeRuleGenerators.Chain(leaf, wrap, depth));

    // ---- 2. Values handed from one proved method to another -----------------------------------------------------

    public static TheoryData<TvWrap, int, string> HandOffs()
    {
        var data = new TheoryData<TvWrap, int, string>();
        // The non-null walk follows a part down to the ninth wrapper (MaxNestedNonNullDepth 8, counted from 0) and refuses what is
        // nested past it; both sides are pinned, so moving the limit either way is red.
        foreach (var wrap in new[] { TvWrap.Box, TvWrap.Tuple, TvWrap.Result })
        {
            foreach (var depth in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 })
            {
                data.Add(wrap, depth, "VER102");
            }

            foreach (var depth in wrap == TvWrap.Box ? new[] { 10, 16, 20 } : [10, 16])
            {
                data.Add(wrap, depth, "VER101");
            }
        }

        foreach (var wrap in new[] { TvWrap.Nullable, TvWrap.List, TvWrap.Dictionary, TvWrap.Set })
        {
            data.Add(wrap, 1, "VER102");
            data.Add(wrap, 2, "VER102");
        }

        return data;
    }

    /// <summary>
    /// <c>App.Mid</c> takes a value whose leaf may be null and hands it to <c>Lib.Take</c>, whose type says it is not. Nothing
    /// builds the value, so only the hand-off (the non-null walk) can refuse it: with a leaf-specific reason down to the limit
    /// depth, and with "nests too deep" past it, never a proof.
    /// </summary>
    [Theory]
    [MemberData(nameof(HandOffs))]
    public void NullLeaf_HandedOnByAProvedMethod_IsRefusedAtEveryDepth(TvWrap wrap, int depth, string expectedId)
    {
        var shape = TvTypeRuleGenerators.Chain(TvLeaf.NonNullReference, wrap, depth);
        var source = TvTypeRuleGenerators.HandOffProgram(shape);
        var errors = Errors(source, shell: false).Where(r => About(r, "App.Mid")).ToList();
        Assert.True(errors.Count > 0 && errors.TrueForAll(r => string.Equals(r.Id, expectedId, StringComparison.Ordinal)), $"{shape}: expected only {expectedId}, got\n{string.Join('\n', errors.Select(e => e.Id + " " + e.Text))}\n{source}");
        Assert.Contains(errors, r => string.Equals(expectedId, "VER102", StringComparison.Ordinal) ? r.Text.Contains("may be null", StringComparison.Ordinal) : r.Text.Contains("levels deep", StringComparison.Ordinal));
    }

    // ---- 3. Values passed in by code that is not proved ---------------------------------------------------------

    private static TheoryData<int> Depths(int from, int to)
    {
        var data = new TheoryData<int>();
        for (var depth = from; depth <= to; depth++)
        {
            data.Add(depth);
        }

        return data;
    }

    public static TheoryData<int> TupleDepthsVer008Follows() => Depths(1, 8);

    /// <summary>
    /// <c>Shell.Go</c> is not proved and passes a tuple whose leaf may be null into <c>Lib.Take</c>: VER008 names the part, down to
    /// the 8 levels the entry contract walks (<c>CageEntryContract</c>'s <c>MaxDepth</c>). A tuple is a value type, so the value's
    /// own nullability does not decide: only the walk of its parts does.
    /// </summary>
    [Theory]
    [MemberData(nameof(TupleDepthsVer008Follows))]
    public void NullLeafOfATuple_PassedByUnprovedCode_IsVer008(int depth)
    {
        var shape = TvTypeRuleGenerators.Chain(TvLeaf.NonNullReference, TvWrap.Tuple, depth);
        var source = TvTypeRuleGenerators.ShellProgram(shape);
        var errors = Errors(source, shell: true);
        Assert.Contains(errors, r => string.Equals(r.Id, "VER008", StringComparison.Ordinal) && r.Text.Contains("is not null", StringComparison.Ordinal) && r.Text.Contains("Item1", StringComparison.Ordinal));
    }

    // ---- 4. The twins that are valid, so that a refusal above is about the leaf and not the shape --------------

    [Theory]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Box, 1)]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Box, 8)]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Tuple, 1)]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Tuple, 4)]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Set, 1)]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Result, 1)]
    [InlineData(TvLeaf.NonNullReference, TvWrap.Result, 4)]
    [InlineData(TvLeaf.Invariant, TvWrap.Box, 1)]
    [InlineData(TvLeaf.Invariant, TvWrap.Box, 4)]
    [InlineData(TvLeaf.Invariant, TvWrap.Tuple, 2)]
    [InlineData(TvLeaf.Invariant, TvWrap.Set, 1)]
    [InlineData(TvLeaf.Invariant, TvWrap.Result, 2)]
    [InlineData(TvLeaf.Alias, TvWrap.Box, 1)]
    [InlineData(TvLeaf.Alias, TvWrap.Box, 4)]
    [InlineData(TvLeaf.Alias, TvWrap.Tuple, 2)]
    [InlineData(TvLeaf.Alias, TvWrap.Set, 1)]
    [InlineData(TvLeaf.Alias, TvWrap.Result, 2)]
    public void ValidLeaf_IsProved(TvLeaf leaf, TvWrap wrap, int depth)
    {
        var source = TvTypeRuleGenerators.Program(TvTypeRuleGenerators.Chain(leaf, wrap, depth), valid: true);
        var errors = Errors(source, shell: false).Where(r => About(r, "App.Go")).ToList();
        Assert.True(errors.Count == 0, $"refused:\n{string.Join('\n', errors.Select(e => e.Id + " " + e.Text))}\n{source}");
    }

    // ---- 5. The gap that is known (it fails when its issue is fixed: delete it and what it keeps out) -------------

    /// <summary>
    /// #400: the members of a set of a type with an <c>[Invariant]</c> are handed on unchecked (a list is refused).
    /// When this fails, #400 is fixed: delete this test and <see cref="TvTypeRuleGenerators.KnownGap"/>.
    /// </summary>
    [Fact]
    public void SetOfInvariant_IsStillHandedOnUnchecked_see400()
    {
        var shape = TvTypeRuleGenerators.Chain(TvLeaf.Invariant, TvWrap.Set, 1);
        Assert.True(TvTypeRuleGenerators.KnownGap(shape));
        var errors = Errors(TvTypeRuleGenerators.Program(shape, valid: false), shell: false).Where(r => About(r, "App.Go")).ToList();
        Assert.True(errors.Count == 0, "#400 looks fixed: delete this test and KnownGap. " + string.Join('\n', errors.Select(e => e.Id + " " + e.Text)));
    }
    // ---- 4b. The prover assumes no more than the entry check enforces (#402, #403) ------------------------------

    private static string Items(int depth) => string.Concat(Enumerable.Repeat(".Item1", depth));

    /// <summary>A proved method that reads the size of the leaf of a tuple <paramref name="depth"/> deep, with no null check.</summary>
    private static string TupleLeafReader(int depth)
    {
        var type = TvTypeRuleGenerators.TypeText(TvTypeRuleGenerators.Chain(TvLeaf.NonNullReference, TvWrap.Tuple, depth));
        return $$"""
            #nullable enable
            using Verifiable.Contracts;
            [Verifiable] public sealed record Square(int Size);
            [Verifiable] public static class Lib
            {
                public static int Take({{type}} v) { Spec.Ensures<int>(r => r >= int.MinValue, "Any."); return v{{Items(depth)}}.Size; }
            }
            """;
    }

    /// <summary>Down to the depth VER008 walks, the leaf is assumed not null, because VER008 checks it.</summary>
    [Theory]
    [MemberData(nameof(TupleDepthsVer008Follows))]
    public void TupleLeafWithinTheEntryDepth_IsAssumedNotNull(int depth)
    {
        var errors = Errors(TupleLeafReader(depth), shell: false);
        Assert.True(errors.Count == 0, string.Join('\n', errors.Select(e => e.Id + " " + e.Text)));
    }

    public static TheoryData<int> TupleDepthsPastTheEntryCheck()
    {
        var data = Depths(9, 10);
        data.Add(16);
        return data;
    }

    /// <summary>#402: past the 8 levels VER008 walks, nothing is assumed of the leaf, so a reader of it is not proved.</summary>
    [Theory]
    [MemberData(nameof(TupleDepthsPastTheEntryCheck))]
    public void TupleLeafPastTheEntryDepth_IsNotAssumedNotNull(int depth)
    {
        var errors = Errors(TupleLeafReader(depth), shell: false);
        Assert.True(errors.Exists(r => string.Equals(r.Id, "VER102", StringComparison.Ordinal) && About(r, "Lib.Take") && r.Text.Contains("null", StringComparison.Ordinal)),
            "PROVED a read of a part nothing checks: " + string.Join('\n', errors.Select(e => e.Id + " " + e.Text)));
    }

    /// <summary>#403: the payload of a <c>Result</c> that unproved code passes in is checked, down to the depth VER008 walks.</summary>
    [Theory]
    [MemberData(nameof(TupleDepthsVer008Follows))]
    public void NullPayloadOfAResult_PassedByUnprovedCode_IsVer008(int depth)
    {
        var source = TvTypeRuleGenerators.ShellProgram(TvTypeRuleGenerators.Chain(TvLeaf.NonNullReference, TvWrap.Result, depth));
        var errors = Errors(source, shell: true);
        Assert.Contains(errors, r => string.Equals(r.Id, "VER008", StringComparison.Ordinal) && r.Text.Contains(".Value", StringComparison.Ordinal) && r.Text.Contains("is not null", StringComparison.Ordinal));
    }
}
