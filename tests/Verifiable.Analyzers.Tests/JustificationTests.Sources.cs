using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Every place a value can come from, and the false proofs of #364 that were open.</summary>
public partial class JustificationTests
{
    private const string Square = "public sealed record Square(int Size); public sealed record Box(Square Item); public readonly record struct W(Square Item); ";

    private static Proof364 From(string members, string id = "VER102", string reason = "is not null", string proof = "new Square(1)", string removed = "null!") =>
        new(Square + Class(members), proof, removed, id, reason);

    private static Proof364 ErrorRow(string members) => From(members, "VER102", "must be non-null", "(new Square(1), 0)", "r.Error");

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
        // #428: storage nothing sets holds default, which was never checked. Written as `= default`, it is proved like any value.
        ["static-without-initializer"] = From("static readonly Square S{P}; public static int Use() => S.Size;", "VER101", "left at `default`", " = new Square(1)", ""),
        ["static-property-without-initializer"] = From("static Square S { get; }{P} public static int Use() => S.Size;", "VER101", "left at `default`", " = new Square(1);", ""),
        ["static-of-a-tuple-without-initializer"] = From("static readonly (Square, int) S{P}; static int Take((Square, int) v) => v.Item1.Size; public static int Use() => Take(S);",
            "VER101", "left at `default`", " = (new Square(1), 0)", ""),
        ["instance-field-not-set-by-the-constructor"] = From("public sealed record H { public readonly Square Item; public H() { {P} } } public static int Use(H h) => h.Item.Size;",
            "VER101", "left at `default`", "Item = new Square(1);", ""),
        // #426: nothing checks the Error of a Result that comes in, so its parts are proved where it is handed on.
        ["result-error-argument"] = ErrorRow("public static int Use(Result<int, (Square, int)> r) => r.IsSuccess ? 0 : Take({P}); static int Take((Square, int) v) => v.Item1.Size;"),
        ["result-error-through-a-local"] = ErrorRow("public static int Use(Result<int, (Square, int)> r) { if (r.IsSuccess) return 0; var e = {P}; return Take(e); } static int Take((Square, int) v) => v.Item1.Size;"),
        ["result-error-returned"] = ErrorRow("public static (Square, int) Use(Result<int, (Square, int)> r) => r.IsSuccess ? (new Square(1), 0) : {P};"),
        ["result-error-stored"] = ErrorRow("public sealed record H((Square, int) Pair); public static H Use(Result<int, (Square, int)> r) => new H(r.IsSuccess ? (new Square(1), 0) : {P});"),
        ["out-of-try-get-value"] = From("public static int Use() => ImmutableDictionary<int, Square>.Empty.Add(1, {P}).TryGetValue(1, out var s) ? s.Size : 0;", reason: "non-null"),
        // A ref parameter is refused outright, so no value comes in by one.
        ["ref-parameter"] = From("static int F({P}Square s) => s.Size; public static int Use(Square v) => F({P}v);", "VER001", "ref", "", "ref "),
        ["pattern-variable"] = From("static int F(Square s) => s is var v ? v.Size : 0; public static int Use() => F({P});"),
        ["deconstruction"] = From("public static int Use() { var (a, b) = ((Square){P}, 1); return a.Size; }", reason: "non-null"),
        ["tuple-element"] = From("public static int Use() { var t = (A: (Square){P}, B: 1); return t.A.Size; }", reason: "non-null"),
        ["dictionary-value"] = From("public static int Use() => ImmutableDictionary<int, Square>.Empty.Add(1, {P})[1].Size;", reason: "non-null"),
        // A lambda's safety is one quantified goal; a result that may be null also makes the premises contradict (VER105).
        ["linq-result"] = From("public static int Use() => ImmutableList.Create<int>(1).Select(i => (Square){P}).First().Size;", reason: "Quantified lambda") with
        { Also = ("VER105", "contradict"), },
        ["lambda-parameter"] = From("public static int Use() => ImmutableList.Create<Square>().Add({P}).Select(s => s.Size).First();", reason: "non-null") with
        { Also = ("VER102", "Quantified lambda"), },
        ["cast"] = From("public static int Use() => ((Square){P}).Size;", reason: "non-null"),
        ["interface-default-member"] = From("public interface I { Square M() => {P}; } public sealed record C : I; public static int Use() => ((I)new C()).M().Size;", reason: "non-null"),
        ["primary-constructor"] = From("public readonly record struct C(Square S) { public int M() => S.Size; } public static int Use() => new C({P}).M();", reason: "non-null"),
        // The `field` keyword is not modelled, so a getter that reads it is refused.
        ["field-keyword"] = From("public sealed record H { public Square Item { {P} } = new Square(1); } public static int Use(H h) => h.Item.Size;", "VER101", "k__BackingField", "get;", "get => field;"),
    };

    private const string Deep =
        "public readonly record struct Leaf(Square S); public readonly record struct A(Leaf L); public readonly record struct C7(A Next); " +
        "public readonly record struct C6(C7 Next); public readonly record struct C5(C6 Next); public readonly record struct C4(C5 Next); " +
        "public readonly record struct C3(C4 Next); public readonly record struct C2(C3 Next); public readonly record struct C1(C2 Next); " +
        "public readonly record struct Top(C1 Deep, A Shallow); ";


    /// <summary>A type first cut off by depth (under Deep) is met again nearer the top (Shallow): its default still counts.</summary>
    [Fact]
    public async Task ADefaultPastADepthCut_IsReportedAtTheBoundary()
    {
        var source = Program("public sealed record Square(int Size); " + Deep + Class(
            "public static int Read(Top t) => t.Shallow.L.S.Size; [Unverifiable] public static void Shell() => Read(default);"));
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());
        Assert.Contains(diags, d => Is(d, "VER008", "default"));
    }

    [Theory]
    [InlineData("static readonly int S; public static int Use() => S;")]
    [InlineData("public sealed record H { public Square Item { get; init; } } public static int Use(H h) => h.Item.Size;")]
    [InlineData("static readonly (int, int) S; public static int Use() => S.Item1;")]
    [InlineData("static readonly Square? S; public static int Use() => S is null ? 0 : S.Size;")]
    [InlineData("public sealed record H { public required Square Item { get; init; } } public static int Use(H h) => h.Item.Size;")]
    [InlineData("public sealed record H { public Square Item { get; } public H(int n) { if (n > 0) { Item = new Square(n); } else { Item = new Square(1); } } } public static int Use(H h) => h.Item.Size;")]
    public async Task StorageThatHoldsACheckedValue_IsProved(string members) => await AssertProved(Program("public sealed record Square(int Size); " + Class(members)));

    /// <summary>Code that is not proved: <c>VER008</c> follows the paths of a constructor, a static one too.</summary>
    [Theory]
    [InlineData("static H() { if (int.MaxValue > 0) { S = new(1); } else { S = new(2); } } static readonly Held S;", false)]
    [InlineData("static H() { try { H.S = new(1); } finally { } } static readonly Held S;", false)]
    [InlineData("static H() { if (int.MaxValue > 0) { S = new(1); } } static readonly Held S;", true)]
    [InlineData("readonly Held S; H(int n) { if (n > 0) { return; } S = new(n); }", true)]
    [InlineData("static H() { Held S; S = new(1); } static readonly Held S;", true)]
    [InlineData("static H() { Other.S = new(1); } static readonly Held S; static class Other { public static Held S; }", true)]
    public async Task UncheckedStorage_IsReportedUnlessEveryPathSetsIt(string members, bool reported)
    {
        var source = InboundBoundaryCrossingTests.Domain + "public readonly record struct Held(Customer Item) { public Held(int n) : this(new Customer(\"c\")) { } } public sealed class H { " + members + " }";
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());
        // The domain writes a `default` of an alias in proved code, which is VER008 in every build (#366): not this test's.
        Assert.Equal(reported, diags.Any(d => d.Id is "VER008" && !d.Properties.ContainsKey("Way")));
    }

    [Theory]
    [InlineData("public static int Use(Result<int, Square?> r) => r.IsSuccess || r.Error is null ? 0 : r.Error.Size;")]
    [InlineData("public static int Use() { var r = Result<int, (Square, int)>.Fail((new Square(1), 0)); return r.IsSuccess ? 0 : Take(r.Error); } static int Take((Square, int) v) => v.Item1.Size;")]
    [InlineData("public static int Use(Result<int, (int, int)> r) => r.IsSuccess ? 0 : Take(r.Error); static int Take((int, int) v) => v.Item1;")]
    public async Task AnErrorThatIsTestedBuiltHereOrHasNoRule_IsAccepted(string members) => await AssertProved(Program("public sealed record Square(int Size); " + Class(members)));

    /// <summary>#417: what C# only warns about, passed where a part is taken as not null.</summary>
    [Theory]
    [InlineData("Read(new G<Square?>(null)!)", "int Read(G<Square> r) => r.Value.Size", true)]
    [InlineData("Read((G<Square>)new G<Square?>(null))", "int Read(G<Square> r) => r.Value.Size", true)]
    [InlineData("Read(new G<(Square?, int)>((null, 0))!)", "int Read(G<(Square, int)> r) => r.Value.Item1.Size", true)]
    [InlineData("Read(ImmutableList.Create<Square?>(null)!)", "int Read(System.Collections.Generic.IReadOnlyList<Square> r) => r[0].Size", true)]
    [InlineData("Read(new G<Square>(new Square(1)))", "int Read(G<Square> r) => r.Value.Size", false)]
    [InlineData("Read(new G<Square>(new Square(1)))", "int Read(G<Square?> r) => 0", false)]
    public async Task APartThatMayBeNullWhereTheParameterSaysNot_IsReported(string call, string member, bool reported)
    {
        var source = Program("public sealed record Square(int Size); public sealed record G<T>(T Value); " + Class(
            "public static " + member + "; [Unverifiable] public static void Shell() => " + call + ";"));
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());
        Assert.Equal(reported, diags.Any(d => d.Id is "VER008"));
    }

    /// <summary>A member an object initializer may set is asked about where the value is made: <c>VER008</c>.</summary>
    [Theory]
    [InlineData("new H()", true)]
    [InlineData("new H { }", true)]
    [InlineData("new H { Item = new Square(1) }", false)]
    public async Task AConstructionThatLeavesAMemberUnset_IsReported(string made, bool reported)
    {
        var source = Program("public sealed record Square(int Size); public sealed record H { public Square Item { get; init; } } " + Class(
            "public static int Read(H h) => h.Item.Size; [Unverifiable] public static void Shell() => Read(" + made + ");"));
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts, new InboundBoundaryAnalyzer());
        Assert.Equal(reported, diags.Any(d => d.Id is "VER008"));
    }
}
