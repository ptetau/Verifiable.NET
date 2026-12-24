using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>The false proofs of #364, each refused and each with a run that shows the program breaks, beside what is accepted.</summary>
public partial class JustificationTests
{
    private const string Read = "public static int Read(H h) => h.S.Size; [Unverifiable] public static object Shell() ";

    /// <summary><c>P.Shell</c> throws a <see cref="NullReferenceException"/> in proved code, so the build must refuse it.</summary>
    [Theory]
    // #428: nothing sets the storage.
    [InlineData("", "static readonly Square S; static int Use() => S.Size; [Unverifiable] public static object Shell() => Use();", "VER101")]
    [InlineData("public sealed record H { public Square S { get; } public H(int n) { Square S; S = new(n); } } ", Read + "=> Read(new H(1));", "VER101")]
    [InlineData("public sealed record H { public Square S { get; } public H(Square S) { S = S; } } ", Read + "=> Read(new H(new Square(1)));", "VER101")]
    [InlineData("public readonly record struct H { public readonly Square S; public H(int n) : this() { } } ", Read + "=> Read(new H(1));", "VER101")]
    [InlineData("public sealed record H { public required Square S { get; init; } [SetsRequiredMembers] public H() { } } ", Read + "=> Read(new H());", "VER101")]
    [InlineData("public record B { public Square S { get; init; } } public sealed record H : B { public H() { } } ", Read + "=> Read(new H());", "VER101")]
    [InlineData("public record H { public Square S { get; } = new(1); public H() { } protected H(H other) { } } ", Read + "=> Read(new H() with { });", "VER101")]
    // #426: the Error of a Result is handed on.
    [InlineData("", "public static int Use(Result<int, (Square, int)> r) => r.IsSuccess ? 0 : Take(r.Error); static int Take((Square, int) v) => v.Item1.Size; " +
        "[Unverifiable] public static object Shell() => Use(Result<int, (Square, int)>.Fail(default));", "VER102")]
    // #417: a nullable part is passed where the parameter has none.
    [InlineData(G, ReadG + "=> Read(new G<Square?>(null)!);", "VER008")]
    [InlineData(G, ReadG + "{ G<Square> g = new G<Square?>(null)!; return Read(g); }", "VER008")]
    [InlineData(G, ReadG + "=> Read(Environment.TickCount64 >= 0 ? new G<Square?>(null)! : new G<Square>(new Square(1)));", "VER008")]
    [InlineData(G, ReadG + "{ G<Square>? none = null; return Read(none ?? new G<Square?>(null)!); }", "VER008")]
    [InlineData(G, "public static int Read(G<G<Square>> r) => r.Value.Value.Size; [Unverifiable] public static object Shell() " +
        "{ G<G<Square>> g = new G<G<Square?>>(new G<Square?>(null))!; return Read(g); }", "VER008")]
    [InlineData(G + "public sealed record H(G<Square> B); ", "public static int Read(H h) => h.B.Value.Size; [Unverifiable] public static object Shell() " +
        "{ G<Square> g = new G<Square?>(null)!; return Read(new H(g)); }", "VER008")]
    // #364: a type first cut off by depth is met again nearer the top.
    [InlineData(Deep, "public static int Read(Top t) => t.Shallow.L.S.Size; [Unverifiable] public static object Shell() => Read(default);", "VER008")]
    // #434 review: a derived constructor that claims to set the required member; a static of another instantiation; a `with`,
    // which writes a copy; a setter that drops what it is given.
    [InlineData("public record B { public required Square S { get; init; } public B() { } } public sealed record H : B { [SetsRequiredMembers] public H() { } } ",
        Read + "=> Read(new H());", "VER101")]
    [InlineData("public sealed record H { public Square S { get; init => _ = value; } public H() { S = new Square(1); } } ", Read + "=> Read(new H());", "VER101")]
    // A type argument stored through a nested type, which names it only as its containing type's.
    [InlineData("public sealed record H<T> { private sealed record Node(T V); private readonly Node _n; public H(T v) { _n = new Node(v); } public T Get() => _n.V; } ",
        "public static int Read(H<Square> h) => h.Get().Size; [Unverifiable] public static object Shell() => Read(new H<Square?>(null)!);", "VER008")]
    [InlineData("public sealed record H<T> { public sealed record Node(T V); public H(Node n) { N = n; } public Node N { get; } public T Get() => N.V; } ",
        "public static int Read(H<Square> h) => h.Get().Size; [Unverifiable] public static object Shell() => Read(new H<Square?>(new H<Square?>.Node(null))!);", "VER008")]
    public async Task AFalseProofOfTheIssue_IsRefused_AndItsProgramThrows(string types, string members, string id)
    {
        var source = "using System.Diagnostics.CodeAnalysis;\n" + Program("public sealed record Square(int Size); " + types + Class(members));
        Assert.Contains(await Refusals(source), d => string.Equals(d.Id, id, StringComparison.Ordinal));
        AssertThrows(source);
    }

    /// <summary>
    /// #434 review: storage of code that is not proved. A static constructor that sets another instantiation's static, and a
    /// <c>with</c> in a struct's constructor, which writes a copy, leave it at its default.
    /// </summary>
    [Theory]
    [InlineData("[Unverifiable] public sealed class H<T> { public static Held S; static H() { H<int>.S = new(1); } } ",
        "[Unverifiable] public static object Shell() => H<string>.S.Item.Size;")]
    [InlineData("[Unverifiable] public readonly record struct H { public Held S { get; init; } public H(int n) { var c = this with { S = new Held(n) }; } } ",
        "[Unverifiable] public static object Shell() => new H(1).S.Item.Size;")]
    public async Task StorageLeftAtItsDefault_IsReported_AndReadingItThrows(string types, string members)
    {
        var source = Program("public sealed record Square(int Size); public readonly record struct Held(Square Item) { public Held(int n) : this(new Square(1)) { } } " +
            types + Class(members));
        Assert.Contains(await Refusals(source), d => Is(d, "VER008", "H.S"));
        AssertThrows(source);
    }

    /// <summary>A default no rule of its type admits throws nothing by itself.</summary>
    [Theory]
    [InlineData("[TypeAlias<int>(\"Positive.\")] public readonly partial record struct H { public static bool IsValid(int value) => value > 0; } ")]
    [InlineData("public readonly record struct H(int N) { [Invariant(\"Positive.\")] public bool Ok => N > 0; } ")]
    public async Task AStaticOfAStructWithARule_ThatNothingSets_IsRefused(string type) =>
        Assert.Contains(await Refusals(Program(type + Class("static readonly H S; public static H Use() => S;"))), d => Is(d, "VER101", "left at `default`"));

    [Theory]
    [InlineData("public sealed record H { public Square S { get; } public H(int n) { switch (n) { case 0: S = new(0); break; default: S = new(n); break; } } } ")]
    [InlineData("public sealed record H { public Square S { get; } public H(int n) { checked { S = new(n); } } } ")]
    [InlineData("public readonly record struct H { public readonly Square S; public H(int n) { this = new H(new Square(n)); } public H(Square s) { S = s; } } ")]
    [InlineData("public sealed record H { public Square S { get; } public H(int n) { if (n > 0) { S = new(n); return; } S = new(1); } } ")]
    [InlineData("public sealed record H { public Square S { get; } public H(Square S) => this.S = S; public H() : this(new Square(1)) { } } ")]
    [InlineData("public sealed record H { public required Square S { get; init; } public H() { } } ")]
    [InlineData("public record B { public Square S { get; init; } } public sealed record H : B { public H() { S = new(1); } } ")]
    public async Task StorageSetOnEveryPath_IsProved(string type) =>
        Assert.Empty(await Refusals(Program("public sealed record Square(int Size); " + type + Class("public static int Read(H h) => h.S.Size;"))));

    [Theory]
    [InlineData("=> Read(new G<Square>(new Square(1)));")]
    [InlineData("{ G<Square> g = new G<Square>(new Square(1)); return Read(g); }")]
    [InlineData("=> Read(Environment.TickCount64 >= 0 ? new G<Square>(new Square(1)) : Made());")]
    public async Task APartThatIsCertain_IsAccepted(string call) =>
        Assert.Empty(await Refusals(Program("public sealed record Square(int Size); " + G + Class(
            "public static G<Square> Made() => new G<Square>(new Square(2)); " + ReadG + call))));

    /// <summary>#434 review: nothing here is assumed that the code could break.</summary>
    [Theory]
    // The Error of a Result is never assumed on entry.
    [InlineData("", TakeResult + "[Unverifiable] public static int Shell(Result<int, Err> s) => Take(s);")]
    [InlineData("", TakeResult + "[Unverifiable] public static int Shell() => Take(Result<int, Err>.Ok(5));")]
    [InlineData("", TakeResult + "[Unverifiable] public static int Shell(int id) => Take(id > 0 ? Result<int, Err>.Ok(id) : Result<int, Err>.Fail(new Err(\"x\")));")]
    [InlineData("[Unverifiable] public static class Repo { public static Result<int, Err> Get(int id) => Result<int, Err>.Ok(id); } ",
        TakeResult + "[Unverifiable] public static int Shell(int id) => Take(Repo.Get(id));")]
    // A type argument that stores nothing, and a call on a generic value, which is a call on a plain one.
    [InlineData("public readonly record struct Id<T>(int N); ", "public static int Take(Id<Square> id) => id.N; [Unverifiable] public static int Shell(Id<Square> s) => Take(s);")]
    [InlineData("public readonly record struct Id<T>(int N) { public int Raw() => N; } ", "[Unverifiable] public static int Shell(Id<Square> s) => s.Raw();")]
    [InlineData("public sealed record Page<T>(T First) { public int Count() => 1; } ", "[Unverifiable] public static int Shell(Page<Square> p) => p.Count();")]
    // A partial constructor, and a base constructor that sets what the derived one says is set.
    [InlineData("public sealed partial record H { public Square S { get; } public partial H(int n); public partial H(int n) { S = new Square(n); } } ",
        "public static int Take(H h) => h.S.Size; [Unverifiable] public static int Shell() => Take(new H(1));")]
    [InlineData("public record B { public required Square S { get; init; } [SetsRequiredMembers] public B() { S = new(1); } } public sealed record H : B { [SetsRequiredMembers] public H() { } } ",
        "public static int Take(H h) => h.S.Size; [Unverifiable] public static int Shell() => Take(new H());")]
    public async Task WhatNothingCanBreak_IsAccepted(string types, string members) =>
        Assert.Empty(await Refusals("using System.Diagnostics.CodeAnalysis;\n" + Program("public sealed record Square(int Size); public sealed record Err(string Msg); " + types + Class(members))));

    /// <summary>A widened part is still asked of a receiver, and the Value of a Result is still assumed.</summary>
    [Theory]
    [InlineData("public static int Take(Result<Square, Err> r) => r.IsSuccess ? r.Value.Size : 0; [Unverifiable] public static int Shell() => Take(Result<Square, Err>.Ok(null!));")]
    [InlineData("public static int Take(Result<Square, Err> r) => r.IsSuccess ? r.Value.Size : 0; [Unverifiable] public static int Shell(Result<Square, Err> s) => Take(s);")]
    [InlineData("[Unverifiable] public static int Shell() { G<Square> g = new G<Square?>(null)!; return g.Size(); }")]
    public async Task APartStillAssumed_IsReported(string members) =>
        Assert.Contains(await Refusals(Program("public sealed record Square(int Size); public sealed record Err(string Msg); public sealed record G<T>(T Value) { public int Size() => 1; } " + Class(members))),
            d => d.Id is "VER008");

    private const string TakeResult = "public static int Take(Result<int, Err> r) => r.IsSuccess ? r.Value : 0; ";

    private const string G = "public sealed record G<T>(T Value); ";

    private const string ReadG = "public static int Read(G<Square> r) => r.Value.Size; [Unverifiable] public static object Shell() ";

    /// <summary>The errors of the gatekeeper, the prover and the boundary (<c>VER008</c>), VER104 left out.</summary>
    private static async Task<Diagnostic[]> Refusals(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, InboundBoundaryCrossingTests.EnforceOpts,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new InboundBoundaryAnalyzer()).ConfigureAwait(false);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103" || d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));
        return [.. diags.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "VER104")];
    }

    private static void AssertThrows(string source)
    {
        var library = AnalyzerTestHarness.LibraryCompilation(source, "Witness364", buildProperties: null, generators: null, extraReferences: null);
        using var pe = new MemoryStream();
        var emitted = library.Emit(pe);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        pe.Position = 0;
        var context = new AssemblyLoadContext("justification", isCollectible: true);
        context.Resolving += (_, n) => string.Equals(n.Name, typeof(Spec).Assembly.GetName().Name, StringComparison.Ordinal) ? typeof(Spec).Assembly : null;
        var shell = context.LoadFromStream(pe).GetType("N.P", throwOnError: true)!.GetMethod("Shell")!;
        var thrown = Assert.Throws<TargetInvocationException>(() => shell.Invoke(obj: null, parameters: null));
        Assert.IsType<NullReferenceException>(thrown.InnerException);
    }
}
