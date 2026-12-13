using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #319, #320: where a value is handed on, the checks that it keeps what its readers assume of it (the parts its type says
/// are not null, its type's rules) walk its parts. A reader assumes those facts of every part, at any depth, so a part
/// the walk does not reach must be refused (VER101), never passed over. Before, the non-null check passed over the values
/// and keys of a dictionary, the members of a set, the items of a stack, the parts of a collection's items, the payload
/// of a <c>Nullable&lt;T&gt;</c> and of a <c>Result</c>, and every part more than three levels deep; the rules check passed
/// over collections more than three deep, and parts more than sixteen fields deep.
/// </summary>
public class NestedPartCheckTests
{
    private const string Types = """
        [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
        [Verifiable] public sealed record Box<T>(T Value);
        [Verifiable] public readonly record struct StructBox<T>(T Value);
        [Verifiable] public sealed record Node<T>(T Value, Node<T>? Next);
        [Verifiable] public sealed record Pos(int X) { [Invariant("X must be positive.")] public bool IsPositive => X > 0; }
        [Verifiable] public static class Lib
        {
            public static int Map(ImmutableDictionary<int, Square> d) { Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ContainsKey(1), "k"); Spec.Ensures<int>(r => r == 7, "x"); return d[1].Seven(); }
            public static int Keys(ImmutableDictionary<Square, int> d) { Spec.Ensures<int>(r => r >= 0, "x"); return d.Count; }
            public static int Members(ImmutableHashSet<Square> s) { Spec.Ensures<int>(r => r >= 0, "x"); return s.Count; }
            public static int Stacked(ImmutableStack<Square> s) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
            public static int Boxes(ImmutableList<Box<Square>> xs) { Spec.Requires(xs.Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return xs[0].Value.Seven(); }
            public static int Lists(ImmutableList<ImmutableList<Square>> xs) { Spec.Requires(xs.Count > 0 && xs[0].Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return xs[0][0].Seven(); }
            public static int Payload(StructBox<Square>? b) { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); return b.HasValue ? b.Value.Value.Seven() : 0; }
            public static int Succeeded(Result<Square, string> r) { Spec.Ensures<int>(x => x == 7 || x == 0, "x"); return r.IsSuccess ? r.Value.Seven() : 0; }
            public static int Chain(Node<Square> n) { Spec.Ensures<int>(r => r == 7, "x"); return n.Value.Seven(); }
        }
        """;

    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsErrorFor(Diagnostic d, string method, string id) =>
        d.Severity == DiagnosticSeverity.Error && string.Equals(d.Id, id, StringComparison.Ordinal) &&
        Mentions(d, method);

    private static bool Mentions(Diagnostic d, string method)
    {
        var message = d.GetMessage(CultureInfo.InvariantCulture);
        return message.StartsWith(method + " ", StringComparison.Ordinal) || message.Contains($" {method} ", StringComparison.Ordinal) ||
               message.Contains($" {method}:", StringComparison.Ordinal);
    }

    private static void AssertRefused(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods, string id, string because)
    {
        foreach (var method in methods)
        {
            Assert.True(diags.Any(d => IsErrorFor(d, method, id) && d.GetMessage(CultureInfo.InvariantCulture).Contains(because, StringComparison.Ordinal)),
                $"{method} was not refused with {id} for '{because}':\n{Show(diags)}");
        }
    }

    private static void AssertProved(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));
        foreach (var method in methods)
        {
            Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && Mentions(d, method)),
                $"{method} was refused:\n{Show(diags)}");
        }

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            {{Types}}
            [Verifiable] public static class App
            {
            {{app}}
            }
            """, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());

    private static string Nested(string open, string inner, int levels) =>
        string.Concat(Enumerable.Repeat(open + "<", levels)) + inner + new string('>', levels);

    private static string NewNested(int levels, string inner, string value)
    {
        var made = value;
        for (var i = 1; i <= levels; i++)
        {
            made = $"new {Nested("Box", inner, i)}({made})";
        }

        return made;
    }

    /// <summary>The values and keys of a dictionary, the members of a set, the items of a stack: each is checked as a list's elements are.</summary>
    [Fact]
    public async Task NullItemsOfEveryKindOfCollection_AreErrors()
    {
        var diags = await Analyze("""
                public static int Map() { Spec.Ensures<int>(r => r == 7, "x"); var d = ImmutableDictionary<int, Square?>.Empty.Add(1, null); return Lib.Map(d!); }
                public static int Members() { Spec.Ensures<int>(r => r >= 0, "x"); var s = ImmutableHashSet<Square?>.Empty.Add(null); return Lib.Members(s!); }
                public static int Stacked() { Spec.Ensures<int>(r => r >= 0, "x"); var s = ImmutableStack<Square?>.Empty.Push(null); return Lib.Stacked(s!); }
                public static int MapFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); var d = ImmutableDictionary<int, Square?>.Empty.Add(1, new Square(n)); return Lib.Map(d!); }
                public static int MembersFresh(int n) { Spec.Ensures<int>(r => r >= 0, "x"); var s = ImmutableHashSet<Square?>.Empty.Add(new Square(n)); return Lib.Members(s!); }
                public static int StackedFresh(int n) { Spec.Ensures<int>(r => r >= 0, "x"); var s = ImmutableStack<Square?>.Empty.Push(new Square(n)); return Lib.Stacked(s!); }
            """);
        AssertRefused(diags, ["App.Map", "App.Members", "App.Stacked"], "VER102", "but it is used as a");
        AssertProved(diags, ["App.MapFresh", "App.MembersFresh", "App.StackedFresh"]);
    }

    /// <summary>The parts of each item of a collection whose items are not null: a box in a list, a list in a list.</summary>
    [Fact]
    public async Task NullPartsOfACollectionsItems_AreErrors()
    {
        var diags = await Analyze("""
                public static int Boxes() { Spec.Ensures<int>(r => r == 7, "x"); var xs = ImmutableList.Create(new Box<Square?>(null)); return Lib.Boxes(xs!); }
                public static int Lists() { Spec.Ensures<int>(r => r == 7, "x"); var xs = ImmutableList.Create(ImmutableList<Square?>.Empty.Add(null)); return Lib.Lists(xs!); }
                public static int MapOfBoxes() { Spec.Ensures<int>(r => r >= 0, "x"); var d = ImmutableDictionary<int, Box<Square?>>.Empty.Add(1, new Box<Square?>(null)); return Lib.Members(ImmutableHashSet<Square>.Empty) + Size(d!); }
                public static int Size(ImmutableDictionary<int, Box<Square>> d) { Spec.Ensures<int>(r => r >= 0, "x"); return d.Count; }
                public static int BoxesFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); var xs = ImmutableList.Create(new Box<Square?>(new Square(n))); return Lib.Boxes(xs!); }
                public static int ListsFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); var xs = ImmutableList.Create(ImmutableList<Square?>.Empty.Add(new Square(n))); return Lib.Lists(xs!); }
                public static ImmutableList<Box<Square>> Returned() { var xs = ImmutableList.Create(new Box<Square?>(null)); return xs!; }
            """);
        AssertRefused(diags, ["App.Boxes", "App.Lists", "App.MapOfBoxes"], "VER102", "but it is used as a");
        AssertRefused(diags, ["App.Returned"], "VER102", "but it is used as a");
        AssertProved(diags, ["App.BoxesFresh", "App.ListsFresh"]);
    }

    /// <summary>The payload of a <c>Nullable&lt;T&gt;</c>, when there is one, and the payload of a <c>Result</c> that succeeded.</summary>
    [Fact]
    public async Task NullPartsOfAPayload_AreErrors()
    {
        var diags = await Analyze("""
                public static int Payload() { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); StructBox<Square?>? b = new StructBox<Square?>(null); return Lib.Payload(b!); }
                public static int Succeeded() { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); var r = Result<Square?, string>.Ok(null); return Lib.Succeeded(r!); }
                public static int PayloadFresh(int n) { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); StructBox<Square?>? b = new StructBox<Square?>(new Square(n)); return Lib.Payload(b!); }
                public static int NoPayload() { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); StructBox<Square?>? b = null; return Lib.Payload(b!); }
                public static int SucceededFresh(int n) { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); var r = Result<Square?, string>.Ok(new Square(n)); return Lib.Succeeded(r!); }
                public static int Failed() { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); var r = Result<Square?, string>.Fail("no"); return Lib.Succeeded(r!); }
            """);
        AssertRefused(diags, ["App.Payload", "App.Succeeded"], "VER102", "but it is used as a");
        AssertProved(diags, ["App.PayloadFresh", "App.NoPayload", "App.SucceededFresh", "App.Failed"]);
    }

    /// <summary>
    /// A part nested deeper than the check follows (nine boxes in it is followed, ten is not) is refused, as is a type
    /// that holds a value of itself, which has no last level. Before, everything past three levels was passed over.
    /// </summary>
    [Fact]
    public async Task APartNestedDeeperThanTheCheckGoes_IsRefused()
    {
        var diags = await Analyze($$"""
                public static int Five() { Spec.Ensures<int>(r => r >= 0, "x"); var b = {{NewNested(5, "Square?", "null")}}; return Take5(b!); }
                public static int Take5({{Nested("Box", "Square", 5)}} b) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
                public static int Nine(int n) { Spec.Ensures<int>(r => r >= 0, "x"); var b = {{NewNested(9, "Square?", "new Square(n)")}}; return Take9(b!); }
                public static int Take9({{Nested("Box", "Square", 9)}} b) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
                public static int Ten(int n) { Spec.Ensures<int>(r => r >= 0, "x"); var b = {{NewNested(10, "Square?", "new Square(n)")}}; return Take10(b!); }
                public static int Take10({{Nested("Box", "Square", 10)}} b) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
                public static int Chain(int n) { Spec.Ensures<int>(r => r == 7, "x"); var c = new Node<Square?>(new Square(n), null); return Lib.Chain(c!); }
            """);
        AssertRefused(diags, ["App.Five"], "VER102", "but it is used as a");
        AssertRefused(diags, ["App.Ten", "App.Chain"], "VER101", "nest more than 8 levels deep");
        AssertProved(diags, ["App.Nine", "App.Take9", "App.Take10"]);
    }

    /// <summary>
    /// A value whose parts the check does not follow (here an <c>IReadOnlyList&lt;T&gt;</c>, which may be any
    /// implementation), used as a type that says they are not null, is refused; the same value used as a type that says
    /// no more is not. So is a recursive type, which also stands for the chain of a type that holds a value of itself
    /// (<c>Node&lt;T&gt;</c>): it has no last level to check.
    /// </summary>
    [Fact]
    public async Task APartTheCheckDoesNotFollow_IsRefused()
    {
        var diags = await Analyze("""
                public static int Take(IReadOnlyList<Square> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
                public static int TakeMaybe(IReadOnlyList<Square?> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
                public static int Narrowed(IReadOnlyList<Square?> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return Take(xs!); }
                public static int Widened(IReadOnlyList<Square> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return TakeMaybe(xs); }
                public static int Same(IReadOnlyList<Square> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return Take(xs); }
            """);
        AssertRefused(diags, ["App.Narrowed"], "VER101", "the parts of such a value are not followed");
        AssertProved(diags, ["App.Widened", "App.Same"]);
    }

    /// <summary>
    /// #320: the rules of the items of a collection are checked three collections deep; a fourth is refused where the value
    /// is handed on (returned or passed), never passed over.
    /// </summary>
    [Fact]
    public async Task ACollectionNestedDeeperThanTheRulesCheckGoes_IsRefused()
    {
        var diags = await Analyze($$"""
                public static {{Nested("ImmutableList", "Pos", 4)}} MakeFour(int n) { Spec.Requires(n > 0, "p"); return ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(new Pos(n))))); }
                public static int TakeFour({{Nested("ImmutableList", "Pos", 4)}} l) { Spec.Ensures<int>(r => r >= 0, "x"); return 0; }
                public static int PassFour(int n) { Spec.Requires(n > 0, "p"); Spec.Ensures<int>(r => r >= 0, "x"); return TakeFour(ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(new Pos(n)))))); }
                public static ImmutableDictionary<int, {{Nested("ImmutableList", "Pos", 3)}}> MapOfThree(int n) { Spec.Requires(n > 0, "p"); return ImmutableDictionary<int, {{Nested("ImmutableList", "Pos", 3)}}>.Empty.Add(1, ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(new Pos(n))))); }
                public static {{Nested("ImmutableList", "Pos", 3)}} MakeThree(int n) { Spec.Requires(n > 0, "p"); return ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(new Pos(n)))); }
                public static {{Nested("ImmutableList", "Pos", 3)}} MakeThreeBad() { return ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(new Pos(-1)))); }
                public static {{Nested("ImmutableList", "int", 4)}} MakeFourInts() { return ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(ImmutableList.Create(-1)))); }
            """);
        AssertRefused(diags, ["App.MakeFour", "App.PassFour", "App.MapOfThree"], "VER101", "nested more than 3 collections deep");
        AssertRefused(diags, ["App.MakeThreeBad"], "VER102", "validity rules of its element type");
        AssertProved(diags, ["App.MakeThree", "App.MakeFourInts"]);
    }
    /// <summary>A chain of <paramref name="levels"/> records, each holding the next, the last a list of positions.</summary>
    private static string RecordChain(int levels, string prefix)
    {
        var types = string.Concat(Enumerable.Range(0, levels).Select(i => string.Create(CultureInfo.InvariantCulture, $"[Verifiable] public sealed record {prefix}{i}({prefix}{i + 1} Next);\n"))) +
                    string.Create(CultureInfo.InvariantCulture, $"[Verifiable] public sealed record {prefix}{levels}(ImmutableList<Pos> Items);\n");
        var made = string.Create(CultureInfo.InvariantCulture, $"new {prefix}{levels}(ImmutableList.Create(new Pos(n)))");
        for (var i = levels - 1; i >= 0; i--)
        {
            made = string.Create(CultureInfo.InvariantCulture, $"new {prefix}{i}({made})");
        }

        return types + $$"""
            [Verifiable] public static class {{prefix}}App
            {
                public static {{prefix}}0 Make(int n) { Spec.Requires(n > 0, "p"); return {{made}}; }
            }
            """;
    }

    /// <summary>
    /// #320: the rules of a part more than sixteen fields deep are not checked, and its readers assume them (an item read
    /// from a list there assumes its rules afresh): such a value is refused where it is made. Within the depth it is proved.
    /// </summary>
    [Fact]
    public async Task APartMoreFieldsDeepThanTheRulesCheckGoes_IsRefused()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public sealed record Pos(int X) { [Invariant("X must be positive.")] public bool IsPositive => X > 0; }
            {{RecordChain(15, "Deep")}}
            {{RecordChain(5, "Shallow")}}
            """, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());
        AssertRefused(diags, ["DeepApp.Make"], "VER101", "nested more than 16 levels deep");
        AssertProved(diags, ["ShallowApp.Make"]);
    }
}
