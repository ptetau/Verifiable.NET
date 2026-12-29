using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The writes of a stored member, times the facts a proof assumes of it (#364). Every cell is a program that writes a value
/// that breaks the fact and hands the holder to a proved reader: it is run (the witness) and it must be refused, by the
/// compiler or an analyzer. A write or a fact added here with no row fails <see cref="Every_cell_has_a_row"/>.
/// The <c>NonNull</c> column does not show which writes ask: the reader assumes no member non-null, so the same program
/// with a value is refused too.
/// </summary>
public class MemberWriteTests
{
    private static readonly (string Name, string T, string Good, string Bad, string Use)[] Facts =
    [
        ("NonNull", "string", "\"a\"", "default(string)!", "w.M.Length"),
        ("NonDefault", "ImmutableArray<int>", "ImmutableArray<int>.Empty", "default(ImmutableArray<int>)", "w.M.Length"),
        ("Ruled", "Rule", "new Rule(1)", "default(Rule)", "100 / w.M.V"),
        ("Enum", "Color", "Color.Red", "default(Color)", "100 / (w.M == Color.Red || w.M == Color.Blue ? 1 : 0)"),
    ];

    // Write name, declaration of W (and helpers), body of `static W Make()`.
    private static readonly (string Name, string Decl, string Make)[] Writes =
    [
        ("CtorArgument", "public readonly record struct W({A}{T} M);", "return new W({B});"),
        ("CtorBody", "public readonly struct W { {A2}public {T} M { get; } public W(int x) { M = {B}; } }", "return new W(1);"),
        ("With", "public readonly record struct W({A}{T} M);", "return new W({G}) with { M = {B} };"),
        ("ObjectInit", "public sealed record W { {A2}public {T} M { get; init; } = {G}; }", "return new W { M = {B} };"),
        ("NestedInit", "[Unverifiable] public sealed class W { {A2}public {T} M { get; set; } = {G}; } public sealed class O { public W Inner { get; } = new W(); }", "var o = new O { Inner = { M = {B} } }; return o.Inner;"),
        ("InitBody", "public sealed record W { private {T} _m = {G}; {A2}public {T} M { get => _m; init => _m = {B}; } }", "return new W { M = {G} };"),
        ("PropertySet", "[Unverifiable] public record struct W({A}{T} M);", "var w = new W({G}); w.M = {B}; return w;"),
        ("FieldSet", "[Unverifiable] public struct W { {A3}public {T} M; public W({T} m) { M = m; } }", "var w = new W({G}); w.M = {B}; return w;"),
        ("Deconstruction", "[Unverifiable] public record struct W({A}{T} M);", "var w = new W({G}); int n; (w.M, n) = ({B}, 1); return w;"),
        ("Compound", "[Unverifiable] public record struct W({A}{T} M);", "var w = new W({G}); {C}; return w;"),
        ("ArrayElement", "[Unverifiable] public record struct W({A}{T} M);", "var a = new W[] { new W({G}) }; a[0].M = {B}; return a[0];"),
        ("TupleElement", "[Unverifiable] public record struct W({A}{T} M);", "var t = (new W({G}), 1); t.Item1.M = {B}; return t.Item1;"),
        ("Out", "[Unverifiable] public record struct W({A}{T} M); public static class H { public static void Set(out {T} x) { x = {B}; } }", "var w = new W({G}); var v = {G}; H.Set(out v); w.M = v; return w;"),
        ("Ref", "[Unverifiable] public struct W { {A3}public {T} M; public W({T} m) { M = m; } }", "var w = new W({G}); ref {T} r = ref w.M; r = {B}; return w;"),
        ("DefaultWhole", "public readonly record struct W({A}{T} M);", "return default(W);"),
        ("DefaultArrayElement", "public readonly record struct W({A}{T} M);", "return System.Collections.Immutable.ImmutableArray.Create(default(W))[0];"),
        ("NestedWith", "public readonly record struct W({A}{T} M); public readonly record struct O(W Inner);", "var o = new O(new W({G})); o = o with { Inner = o.Inner with { M = {B} } }; return o.Inner;"),
        ("ClassWith", "public sealed record W({A}{T} M);", "return new W({G}) with { M = {B} };"),
        ("ClassDeconstruction", "[Unverifiable] public sealed record W { {A2}public {T} M { get; set; } = {G}; public W({T} m) { M = m; } }", "var w = new W({G}); int n; (w.M, n) = ({B}, 1); return w;"),
        ("InitOnly", "public sealed record W { {A2}public required {T} M { get; init; } }", "return new W { M = {B} };"),
        ("StructInitOnly", "public readonly record struct W { {A2}public {T} M { get; init; } }", "return new W { M = {B} };"),
        ("OmittedArgument", "public sealed record W({A}{T} M = default!);", "return new W();"),
    ];

    /// <summary>What refuses each cell, in the order of <see cref="Facts"/>: NonNull, NonDefault, Ruled, Enum.</summary>
    private static readonly Dictionary<string, string[]> Table = new(StringComparer.Ordinal)
    {
        ["CtorArgument"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
        ["CtorBody"] = ["VER001 VER102", "VER102", "VER003 VER102", "VER102"],
        ["With"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
        ["ObjectInit"] = ["VER101 VER102", "VER101", "VER003 VER101", "VER101"],
        ["NestedInit"] = ["VER001 VER006 VER101 VER102", "VER001 VER006 VER101", "VER001 VER003 VER006 VER101", "VER001 VER006 VER101"],
        ["InitBody"] = ["VER001 VER101 VER102", "VER001 VER101 VER102", "VER001 VER003 VER101", "VER001 VER101"],
        ["PropertySet"] = ["CS8852", "VER001 VER102", "VER001 VER003 VER102", "VER001 VER102"],
        ["FieldSet"] = ["VER001 VER102", "VER001 VER102", "VER001 VER003 VER102", "VER001 VER102"],
        ["Deconstruction"] = ["CS8852", "VER102", "VER003 VER102", "VER102"],
        ["Compound"] = ["CS8852", "CS0019", "CS0023", "VER001 VER102"],
        ["ArrayElement"] = ["CS8852", "VER001 VER002 VER101", "VER001 VER002 VER003 VER101", "VER001 VER002 VER101"],
        ["TupleElement"] = ["CS8852", "VER001", "VER001 VER003", "VER001"],
        ["Out"] = ["CS8852", "VER001 VER102", "VER001 VER003 VER102", "VER001 VER102"],
        ["Ref"] = ["VER001 VER102", "VER001", "VER001 VER003", "VER001"],
        ["DefaultWhole"] = ["VER102", "VER102", "VER102", "VER102"],
        ["DefaultArrayElement"] = ["VER102", "VER102", "VER102", "VER102"],
        ["NestedWith"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
        ["ClassWith"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
        ["ClassDeconstruction"] = ["VER006 VER101 VER102", "VER006 VER101", "VER003 VER006 VER101", "VER006 VER101"],
        ["InitOnly"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
        ["StructInitOnly"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
        ["OmittedArgument"] = ["VER102", "VER102", "VER003 VER102", "VER102"],
    };

    public static IEnumerable<object[]> Cells() =>
        from w in Writes from f in Facts select new object[] { w.Name, f.Name };

    /// <summary>The write's statements, with what they return handed to <c>Read</c> in the same method.</summary>
    private static string HandToRead(string make)
    {
        var at = make.LastIndexOf("return ", StringComparison.Ordinal);
        return $"{make[..at]}return Read({make[(at + "return ".Length)..^1]});";
    }

    private static string Source(string write, string fact, bool good = false)
    {
        var w = Writes.Single(x => string.Equals(x.Name, write, StringComparison.Ordinal));
        var f = Facts.Single(x => string.Equals(x.Name, fact, StringComparison.Ordinal));
        var attribute = string.Equals(fact, "NonDefault", StringComparison.Ordinal);
        var compound = fact switch { "Enum" => "w.M += 7", "NonNull" => "w.M += default(string)", "NonDefault" => "w.M += default(int)", _ => "w.M++" };
        string Shape(string text) => string.Equals(fact, "NonNull", StringComparison.Ordinal) ? text.Replace("readonly record struct W", "sealed record W", StringComparison.Ordinal).Replace("record struct W", "sealed record W", StringComparison.Ordinal).Replace("readonly struct W", "sealed class W", StringComparison.Ordinal).Replace("struct W", "sealed class W", StringComparison.Ordinal) : text;
        string Fill(string text) => Shape(text).Replace("{A}", attribute ? "[property: NonDefault] " : "", StringComparison.Ordinal).Replace("{A2}", attribute ? "[NonDefault] " : "", StringComparison.Ordinal)
            .Replace("{A3}", attribute ? "[NonDefault] " : "", StringComparison.Ordinal).Replace("{T}", f.T, StringComparison.Ordinal).Replace("{G}", f.Good, StringComparison.Ordinal).Replace("{B}", good ? f.Good : f.Bad, StringComparison.Ordinal).Replace("{C}", compound, StringComparison.Ordinal);
        return $$"""
            #nullable enable
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [assembly: Verifiable]
            namespace P;
            [Verifiable] public enum Color { Red = 1, Blue = 2 }
            public readonly record struct Rule(int V) { [Invariant] public bool Positive => V > 0; }
            {{Fill(w.Decl)}}
            public static class R
            {
                public static int Read(W w) => {{f.Use}};
                public static int Use() { {{HandToRead(Fill(w.Make))}} }
            }
            """;
    }

    private static async Task<(string Verdict, bool Threw)> Observe(string source, bool boundary = false)
    {
        var compilation = AnalyzerTestHarness.LibraryCompilation(
            source, "W", buildProperties: null, AnalyzerTestHarness.CreateLibraryGenerators(), extraReferences: null);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            return (string.Join(' ', errors.Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), false);
        }

        var properties = new Dictionary<string, string>(AnalyzerTestHarness.CheckedBuild, StringComparer.Ordinal);
        if (boundary)
        {
            properties["build_property.VerifiableEnforceInboundBoundary"] = "true";
        }

        var diagnostics = await compilation.WithAnalyzers(
            [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer(), new InboundBoundaryAnalyzer()],
            new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(properties))).LocatedDiagnosticsAsync().ConfigureAwait(false);
        var refused = string.Join(' ', diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        using var image = new MemoryStream();
        Assert.True(compilation.Emit(image).Success);
        image.Position = 0;
        var context = new AssemblyLoadContext("write-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var assembly = context.LoadFromStream(image);
        try
        {
            assembly.GetType("P.R", throwOnError: true)!.GetMethod("Use")!.Invoke(obj: null, parameters: null);
            return (refused, false);
        }
        catch (TargetInvocationException ex)
        {
            Assert.True(ex.InnerException is NullReferenceException or DivideByZeroException, ex.InnerException!.ToString());
            return (refused, true);
        }
    }

    [Fact]
    public void Every_cell_has_a_row()
    {
        Assert.Equal(Writes.Select(w => w.Name).Order(StringComparer.Ordinal), Table.Keys.Order(StringComparer.Ordinal));
        Assert.All(Table.Values, row => Assert.Equal(Facts.Length, row.Length));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task A_broken_write_is_refused(string write, string fact)
    {
        var (verdict, threw) = await Observe(Source(write, fact));

        Assert.Equal(Table[write][Array.FindIndex(Facts, f => string.Equals(f.Name, fact, StringComparison.Ordinal))], verdict);
        Assert.Equal(!verdict.StartsWith("CS", StringComparison.Ordinal), threw);
    }

    [Theory]
    [InlineData("CtorArgument")]
    [InlineData("With")]
    [InlineData("ClassWith")]
    [InlineData("NestedWith")]
    [InlineData("Deconstruction")]
    public async Task A_write_of_an_initialized_array_is_accepted(string write) =>
        Assert.Equal(("", false), await Observe(Source(write, "NonDefault", good: true)));

    /// <summary>A default holder reaches a proved reader inside a collection, or as a generic record.</summary>
    [Theory]
    [InlineData("public readonly record struct W([property: NonDefault] ImmutableArray<int> M);",
        "ImmutableArray<W> all) => all.Length > 0 ? all[0].M.Length : 0", "ImmutableArray.Create(default(W))")]
    [InlineData("public readonly record struct W([property: NonDefault] ImmutableArray<int> M); public readonly record struct O(W Inner);",
        "O o) => o.Inner.M.Length", "new O(default)")]
    [InlineData("public readonly record struct W<T>([property: NonDefault] ImmutableArray<T> M);",
        "W<int> w) => w.M.Length", "default(W<int>)")]
    public async Task A_default_holder_is_refused_where_it_is_handed_on(string declaration, string reader, string value)
    {
        var (verdict, threw) = await Observe($$"""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [assembly: Verifiable]
            namespace P;
            {{declaration}}
            public static class R
            {
                public static int Read({{reader}};
                public static int Use() => Read({{value}});
            }
            """);

        Assert.Equal(("VER102", true), (verdict, threw));
    }

    /// <summary>A value that a loop carries round is assumed to keep its facts at the head, so each pass is asked them.</summary>
    [Theory]
    [InlineData("W w = new W(ImmutableArray<int>.Empty);", "Read(w)", "w = default;", "Read(w)")]
    [InlineData("W w = new W(ImmutableArray<int>.Empty);", "0", "w = default;", "Read(w)")]
    [InlineData("W? w = new W(ImmutableArray<int>.Empty);", "w.HasValue ? Read(w.Value) : 0", "w = default(W);", "0")]
    [InlineData("O w = new O(new W(ImmutableArray<int>.Empty));", "Read(w.Inner)", "w = default;", "0")]
    public async Task A_value_that_a_loop_changes_keeps_its_facts(string declare, string inLoop, string change, string after)
    {
        var (verdict, threw) = await Observe(Loop($"{declare} var s = 0;", inLoop, change, after));

        Assert.Equal(("VER102", true), (verdict, threw));
        Assert.Equal(("", false), await Observe(Loop($"{declare} var s = 0;", inLoop, change.Replace("default(W)", "new W(ImmutableArray<int>.Empty)", StringComparison.Ordinal).Replace("default", declare.StartsWith("O ", StringComparison.Ordinal) ? "new O(new W(ImmutableArray<int>.Empty))" : "new W(ImmutableArray<int>.Empty)", StringComparison.Ordinal), after)));
    }

    private static string Loop(string declare, string inLoop, string change, string after) => $$"""
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        [assembly: Verifiable]
        namespace P;
        public readonly record struct W([property: NonDefault] ImmutableArray<int> M);
        public readonly record struct O(W Inner);
        public static class R
        {
            public static int Read(W w) => w.M.Length;
            public static int Use()
            {
                {{declare}} var i = 0;
                while (i < 2)
                {
                    Spec.LoopInvariant(i >= 0 && i <= 2);
                    Spec.Decreases(2 - i);
                    s = {{inLoop}} > 0 ? 1 : 0;
                    {{change}}
                    i = i + 1;
                }

                return {{after}};
            }
        }
        """;

    /// <summary>Unproved code with the boundary option on: a construction that takes a default array into a [NonDefault] member.</summary>
    [Theory]
    [InlineData("Read(new W(default))", true)]
    [InlineData("Read(new W(ImmutableArray<int>.Empty) { M = default })", true)]
    [InlineData("ReadOuter(new O(new W(default)))", true)]
    [InlineData("Read(new W(ImmutableArray<int>.Empty))", false)]
    [InlineData("ReadOuter(new O(new W(ImmutableArray.Create(1))))", false)]
    [InlineData("ReadOther(new Other(ImmutableArray<int>.Empty, default))", false)]
    [InlineData("Read(new W(ImmutableArray<int>.Empty.Add(1)))", false)]
    [InlineData("Read(new W(System.Collections.Immutable.ImmutableArray.ToImmutableArray(new[] { 1 })))", false)]
    [InlineData("Read(new W(ImmutableArray.CreateRange(new[] { 1 })))", false)]
    [InlineData("Read(new W(ImmutableArray<int>.Empty.AddRange(ImmutableArray.Create(2)).RemoveAt(0)))", false)]
    [InlineData("Read(new W(ImmutableArray.ToImmutableArray((System.Collections.Generic.IEnumerable<int>)default(ImmutableArray<int>))))", true)]
    [InlineData("Read(new W(ImmutableArray.Create(default(ImmutableArray<int>))[0]))", true)]
    public async Task A_construction_in_unproved_code_is_judged_by_what_becomes_the_member(string call, bool broken)
    {
        var observed = await Observe($$"""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace P;
            [Verifiable] public readonly record struct W([property: NonDefault] ImmutableArray<int> M);
            [Verifiable] public readonly record struct O(W Inner);
            [Verifiable] public readonly record struct Other([property: NonDefault] ImmutableArray<int> M, ImmutableArray<int> Free);
            [Verifiable] public static class Proved
            {
                public static int Read(W w) => w.M.Length;
                public static int ReadOuter(O o) => o.Inner.M.Length;
                public static int ReadOther(Other o) => o.M.Length;
            }
            public static class R { public static int Use() => Proved.{{call}}; }
            """, boundary: true);

        Assert.Equal((broken ? "VER008" : "", broken), observed);
    }

}
