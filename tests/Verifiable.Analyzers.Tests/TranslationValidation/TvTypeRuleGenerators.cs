using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GalaxyCheck;

namespace Verifiable.Analyzers.Tests.TranslationValidation;

/// <summary>What wraps the part below it in a generated type (#331 point 3).</summary>
public enum TvWrap
{
    Box,
    Tuple,
    Array,
    List,
    Dictionary,
    Set,
    Nullable,
    Result,
}

/// <summary>The leaf of a generated type: the part whose type rule the invalid value breaks.</summary>
public enum TvLeaf
{
    NonNullReference,
    Alias,
    Invariant,
}

/// <summary>A type nested <see cref="Depth"/> levels deep: <see cref="Wraps"/> from the outside in, then a leaf.</summary>
internal sealed record TvTypeShape(TvLeaf Leaf, IReadOnlyList<TvWrap> Wraps)
{
    public int Depth => Wraps.Count;

    public override string ToString() => $"{Leaf} under {string.Join('>', Wraps)} (depth {Depth.ToString(CultureInfo.InvariantCulture)})";
}

/// <summary>
/// Generators of nested types, and the source text of a method that hands on a value of such a type. The value's leaf is
/// invalid (a null where the type says not null, a default alias, a refined value that is not valid, an object that
/// breaks its <c>[Invariant]</c>); the prover must reject the hand-off at every depth (#331 point 3: Prove(T) is at least Assume(T)).
/// </summary>
internal static class TvTypeRuleGenerators
{
    public const int MinDepth = 1;
    public const int MaxDepth = 20;

    private const string Declarations = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        [TypeAlias<int>("Positive.")]
        public readonly partial record struct PosInt { public static bool IsValid(int value) => value > 0; }
        [Verifiable] public sealed record Square(int Size);
        [Verifiable] public sealed record Account(int Balance) { [Invariant("A balance is never negative.")] public bool NonNegative() => Balance >= 0; }
        [Verifiable] public sealed record Box<T>(T Value);
        [Verifiable] public readonly record struct StructBox<T>(T Value);
        """;

    public static IGen<TvWrap> Wrap() => Gen.Element(Enum.GetValues<TvWrap>());

    public static IGen<TvLeaf> Leaf() => Gen.Element(Enum.GetValues<TvLeaf>());

    public static IGen<TvTypeShape> Shape() =>
        from depth in Gen.Int32().Between(MinDepth, MaxDepth)
        from leaf in Leaf()
        from wraps in Wrap().ListOf().WithCount(depth)
        select new TvTypeShape(leaf, wraps);

    /// <summary>
    /// Whether the prover is known to hand on the shape unchecked: the members of a set whose type has an <c>[Invariant]</c>
    /// (#400). A list of the same type is refused, so the property leaves the set out until that is fixed.
    /// </summary>
    public static bool KnownGap(TvTypeShape shape) => shape.Leaf == TvLeaf.Invariant && shape.Wraps.Contains(TvWrap.Set);

    /// <summary>A chain of one wrapper, for a fixed depth.</summary>
    public static TvTypeShape Chain(TvLeaf leaf, TvWrap wrap, int depth) => new(leaf, Enumerable.Repeat(wrap, depth).ToList());

    private static string LeafType(TvLeaf leaf) => leaf switch
    {
        TvLeaf.NonNullReference => "Square",
        TvLeaf.Alias => "PosInt",
        _ => "Account",
    };

    /// <summary>A leaf value that breaks the leaf's rule.</summary>
    private static string BadLeaf(TvLeaf leaf) => leaf switch
    {
        TvLeaf.NonNullReference => "(Square)null!",
        TvLeaf.Alias => "new PosInt(x)",
        _ => "new Account(-1)",
    };

    private static string GoodLeaf(TvLeaf leaf) => leaf switch
    {
        TvLeaf.NonNullReference => "new Square(1)",
        TvLeaf.Alias => "new PosInt(1)",
        _ => "new Account(1)",
    };

    private static string TypeOf(TvWrap wrap, string inner) => wrap switch
    {
        TvWrap.Box => $"Box<{inner}>",
        TvWrap.Tuple => $"({inner}, int)",
        TvWrap.Array => $"{inner}[]",
        TvWrap.List => $"ImmutableList<{inner}>",
        TvWrap.Dictionary => $"ImmutableDictionary<int, {inner}>",
        TvWrap.Set => $"ImmutableHashSet<{inner}>",
        TvWrap.Nullable => $"StructBox<{inner}>?",
        _ => $"Result<{inner}, string>",
    };

    private static string ValueOf(TvWrap wrap, string inner, string value) => wrap switch
    {
        TvWrap.Box => $"new Box<{inner}>({value})",
        TvWrap.Tuple => $"(({inner})({value}), 1)",
        TvWrap.Array => $"new {inner}[] {{ {value} }}",
        TvWrap.List => $"ImmutableList.Create<{inner}>({value})",
        TvWrap.Dictionary => $"ImmutableDictionary<int, {inner}>.Empty.Add(1, {value})",
        TvWrap.Set => $"ImmutableHashSet<{inner}>.Empty.Add({value})",
        TvWrap.Nullable => $"(StructBox<{inner}>?)new StructBox<{inner}>({value})",
        _ => $"Result<{inner}, string>.Ok({value})",
    };

    public static string TypeText(TvTypeShape shape)
    {
        var type = LeafType(shape.Leaf);
        foreach (var wrap in shape.Wraps.Reverse())
        {
            type = TypeOf(wrap, type);
        }

        return type;
    }

    public static string ValueText(TvTypeShape shape, bool valid)
    {
        var type = LeafType(shape.Leaf);
        var value = valid ? GoodLeaf(shape.Leaf) : BadLeaf(shape.Leaf);
        foreach (var wrap in shape.Wraps.Reverse())
        {
            value = ValueOf(wrap, type, value);
            type = TypeOf(wrap, type);
        }

        return value;
    }

    /// <summary>A program whose <c>App.Go</c> builds a value of the shape and hands it to <c>Lib.Take</c>, which takes the type.</summary>
    public static string Program(TvTypeShape shape, bool valid) => $$"""
        {{Declarations}}
        [Verifiable] public static class Lib
        {
            public static int Take({{TypeText(shape)}} v) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
        }
        [Verifiable] public static class App
        {
            public static int Go(int x) { Spec.Ensures<int>(r => r >= 0, "x"); var v = {{ValueText(shape, valid)}}; return Lib.Take(v!); }
        }
        """;
}
