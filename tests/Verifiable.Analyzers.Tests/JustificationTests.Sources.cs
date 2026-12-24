using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Every place a value can come from, and the open false proofs of #364.</summary>
public partial class JustificationTests
{
    private const string Square = "public sealed record Square(int Size); public sealed record Box(Square Item); public readonly record struct W(Square Item); ";

    private static Proof364 From(string members, string id = "VER102", string reason = "is not null", string proof = "new Square(1)", string removed = "null!") =>
        new(Square + Class(members), proof, removed, id, reason);

    private static readonly Dictionary<string, Proof364> ValueSources = new(StringComparer.Ordinal)
    {
        ["parameter"] = From("static int F(Square s) => s.Size; public static int Use() => F({P});"),
        ["field"] = From("public sealed record H(int N) { public readonly Square Item = {P}; } public static int Use(H h) => h.Item.Size;"),
        ["property"] = From("static int F(Box b) => b.Item.Size; public static int Use() => F(new Box({P}));"),
        ["static-with-initializer"] = From("static readonly Square S = {P}; public static int Use() => S.Size;"),
        ["call-result"] = From("static Square Make() => {P}; public static int Use() => Make().Size;"),
        ["generic-result"] = From("static T Id<T>(T v) => v; public static int Use() => Id<Square>({P}).Size;") with { Also = ("VER102", "is null") },
        ["loop-variable"] = From("public static int Use() { var n = 0; foreach (var s in ImmutableList.Create<Square>().Add({P})) { Spec.LoopInvariant(n >= 0, \"n\"); n = s.Size > 0 ? 1 : 0; } return n; }") with { Also = ("VER102", "is null") },
        ["result-value"] = From("public static int Use() { var r = Result<Square, int>.Ok({P}); return r.IsSuccess ? r.Value.Size : 0; }") with { Also = ("VER102", "is null") },
        ["result-error"] = From("public static int Use() { var r = Result<int, Square>.Fail({P}); return r.IsSuccess ? 0 : r.Error.Size; }") with { Also = ("VER102", "is null") },
        ["nullable-payload"] = From("public static int Use() { W? w = new W({P}); return w.Value.Item.Size; }") with { Also = ("VER102", "is null") },
        ["collection-element"] = From("public static int Use() => ImmutableList.Create<Square>().Add({P})[0].Size;") with { Also = ("VER102", "is null") },
        ["default"] = From("static int F(W w) => w.Item.Size; public static int Use() => F({P});", "VER101", "leaves 'W.Item' null", "new W(new Square(1))", "default"),
        ["with"] = From("static int F(Box b) => b.Item.Size; public static int Use() => F(new Box(new Square(1)) with { Item = {P} });"),
        // No array element is read at all: the array is refused, and an immutable array is what can be proved.
        ["array-element"] = From("public static int Use() => {P}[0].Size;", "VER002", "Square[]",
            proof: "ImmutableArray.Create(new Square(1))", removed: "new[] { new Square(1) }") with
        { Also = ("VER101", "ArrayElementReference") },
        ["loop-invariant"] = From("public static int Use(int n) { Spec.Requires(n >= 0 && n <= 10, \"small\"); var i = 0; while (i < n) { Spec.LoopInvariant(i >= {P} && i <= n, \"bounds\"); Spec.Decreases(n - i, \"left\"); i++; } return i; }",
            "VER102", "bounds", proof: "0", removed: "1"),
    };

    private const string Deep =
        "public readonly record struct Leaf(Square S); public readonly record struct A(Leaf L); public readonly record struct C7(A Next); " +
        "public readonly record struct C6(C7 Next); public readonly record struct C5(C6 Next); public readonly record struct C4(C5 Next); " +
        "public readonly record struct C3(C4 Next); public readonly record struct C2(C3 Next); public readonly record struct C1(C2 Next); " +
        "public readonly record struct Top(C1 Deep, A Shallow); ";

    /// <summary>Programs that are proved and throw from the unproved <c>P.Shell</c>.</summary>
    private static readonly Dictionary<string, string> Gaps = new(StringComparer.Ordinal)
    {
        // #417: a generic value with a nullable type argument passes the entry check.
        ["417-nullable-type-argument"] = "public sealed record Square(int Size); public sealed record G<T>(T Value); " + Class(
            "public static int Read(G<Square> r) => r.Value.Size; [Unverifiable] public static void Shell() => Read(new G<Square?>(null)!);"),
        // #428: a static with no initializer is trusted to hold a valid value.
        ["428-static-without-initializer"] = "public sealed record Square(int Size); " + Class(
            "static readonly (Square, int) S; static int Take((Square, int) v) => v.Item1.Size; public static int Shell() => Take(S);"),
        // #426 part 2: the Error of a Result is handed on unchecked.
        ["426-result-error"] = "public sealed record Square(int Size); " + Class(
            "public static int Read(Result<int, (Square, int)> r) => r.IsSuccess ? 0 : Take(r.Error); static int Take((Square, int) v) => v.Item1.Size; " +
            "[Unverifiable] public static void Shell() => Read(Result<int, (Square, int)>.Fail(default));"),
    };

    /// <summary>A type first cut off by depth (under Deep) is met again nearer the top (Shallow): its default still counts.</summary>
    [Fact]
    public async Task ADefaultPastADepthCut_IsReportedAtTheBoundary()
    {
        var source = Program("public sealed record Square(int Size); " + Deep + Class(
            "public static int Read(Top t) => t.Shallow.L.S.Size; [Unverifiable] public static void Shell() => Read(default);"));
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());
        Assert.Contains(diags, d => Is(d, "VER008", "default"));
    }
}
