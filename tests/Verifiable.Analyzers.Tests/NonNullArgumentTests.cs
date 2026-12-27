using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #268: a method is proved as if each parameter of a non-nullable reference type is not null, a reader of a field or
/// property as if it holds what its type says, and a reader of an element of a collection or tuple likewise. So every
/// place that hands a value to such a type has the goal that it is not null: the arguments of calls (methods,
/// constructors, <c>this(...)</c>, indexers, extension methods' <c>this</c>, <c>in</c> arguments, framework members), the
/// values stored by initializers and <c>with</c>, and the elements of collection expressions and tuples. Each "wrong"
/// method here throws NullReferenceException at run time and was proved before.
/// </summary>
public class NonNullArgumentTests
{
    private const string Types = """
        [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
        [Verifiable] public sealed record Holder(Square S);
        [Verifiable] public sealed record Box<T>(T Value);
        [Verifiable] public sealed record Tag { public required Square S { get; init; } }
        [Verifiable] public sealed record Pair(Square S, int N) { public Pair(int n) : this(n > 0 ? new Square(n) : null!, n) { } }
        [Verifiable] public sealed record Grid(int N) { public int this[Square s] { get { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); } } }
        [Verifiable] public static class Lib
        {
            public static int Seven(Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
            public static int SevenOf(this Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
            public static int InSeven(in Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
            public static int HolderSeven(Holder h) { Spec.Ensures<int>(r => r == 7, "x"); return h.S.Seven(); }
            public static int BoxSeven(Box<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
            public static int TagSeven(Tag t) { Spec.Ensures<int>(r => r == 7, "x"); return t.S.Seven(); }
            public static int PairSeven(Pair p) { Spec.Ensures<int>(r => r == 7, "x"); return p.S.Seven(); }
            public static int TupleSeven((Square S, int N) t) { Spec.Ensures<int>(r => r == 7, "x"); return t.S.Seven(); }
            public static int First(ImmutableList<Square> xs) { Spec.Requires(xs.Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return xs[0].Seven(); }
            public static int Size(ImmutableList<int> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return xs.Count; }
            public static int One<T>(T x) { Spec.Ensures<int>(r => r == 1, "x"); return 1; }
        }
        """;

    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsErrorFor(Diagnostic d, string method) =>
        d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method} fails", StringComparison.Ordinal);

    private static void AssertRefused(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods, string because = "has the non-nullable type")
    {
        foreach (var method in methods)
        {
            Assert.True(diags.Any(d => IsErrorFor(d, method) && d.GetMessage(CultureInfo.InvariantCulture).Contains(because, StringComparison.Ordinal)),
                $"{method} was not refused for '{because}':\n{Show(diags)}");
        }
    }

    private static void AssertProved(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));
        foreach (var method in methods)
        {
            Assert.False(diags.Any(d => IsErrorFor(d, method) || d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains($"{method}:", StringComparison.Ordinal)),
                $"{method} was refused:\n{Show(diags)}");
        }

        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
    }

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app, string types = "") =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            {{Types}}
            {{types}}
            [Verifiable] public static class App
            {
            {{app}}
            }
            """, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());

    /// <summary>nn11: <c>Square? q = null; return Lib.Seven(q);</c> was proved to return 7, in another assembly as here.</summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task NullArgumentForANonNullableParameter_IsAnError_InAnotherAssembly(string setup)
    {
        const string library = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
            [Verifiable] public static class Lib
            {
                public static int Seven(Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
            }
            """;
        const string caller = """
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int Wrong() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return Lib.Seven(q!); }
                public static int Fine(Square? q) { Spec.Ensures<int>(r => r == 7, "x"); return q is null ? 7 : Lib.Seven(q); }
            }
            """;
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.LibraryCompilation(library, "NnaLib", buildProperties: null, generators: null, extraReferences: null).ToMetadataReference()
            : AnalyzerTestHarness.CompileLibraryReference(library, "NnaLib");
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, [reference], buildProperties: null, extraGenerators: null, Analyzers());
        AssertRefused(diags, ["App.Wrong"], "parameter 's' of 'Lib.Seven'");
        AssertProved(diags, ["App.Fine"]);
    }

    /// <summary>Every kind of call: a method, an extension method's <c>this</c>, an <c>in</c> argument, a constructor, an indexer, a framework member, a generic parameter.</summary>
    [Fact]
    public async Task NullArgument_OfEveryKindOfCall_IsAnError()
    {
        var diags = await Analyze("""
                public static int Method() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return Lib.Seven(q!); }
                public static int Extension() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return q!.SevenOf(); }
                public static int In() { Spec.Ensures<int>(r => r == 7, "x"); Square q = null!; return Lib.InSeven(in q); }
                public static int Constructor() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return Lib.HolderSeven(new Holder(q!)); }
                public static int Indexer() { Spec.Ensures<int>(r => r == 7, "x"); return new Grid(1)[null!]; }
                public static int Framework() { Spec.Ensures<int>(r => r == 7, "x"); return Lib.First(ImmutableList<Square>.Empty.Add(null!)); }
                public static int Generic() { Spec.Ensures<int>(r => r == 1, "x"); return Lib.One<Square>(null!); }
                public static int Collection() { Spec.Ensures<int>(r => r >= 0, "x"); ImmutableList<int>? xs = null; return Lib.Size(xs!); }
                public static int Fresh() { Spec.Ensures<int>(r => r == 7, "x"); return Lib.Seven(new Square(1)); }
                public static int Tested(Square? q) { Spec.Ensures<int>(r => r == 7, "x"); return q is null ? 7 : Lib.Seven(q) + q.SevenOf() - 7; }
                public static int NullableGeneric() { Spec.Ensures<int>(r => r == 1, "x"); return Lib.One<Square?>(null); }
                public static int TestedCollection(ImmutableList<int>? xs) { Spec.Ensures<int>(r => r >= 0, "x"); return xs is null ? 0 : Lib.Size(xs); }
                public static int BuiltCollection() { Spec.Ensures<int>(r => r >= 0, "x"); return Lib.Size(ImmutableList<int>.Empty.Add(1)); }
            """);
        AssertRefused(diags, ["App.Method", "App.Extension", "App.In", "App.Constructor", "App.Indexer", "App.Framework", "App.Generic", "App.Collection"]);
        AssertProved(diags, ["App.Fresh", "App.Tested", "App.NullableGeneric", "App.TestedCollection", "App.BuiltCollection"]);
    }

    /// <summary>A value stored in a member: an object initializer, <c>with</c>, a <c>: this(...)</c> call, a property initializer.</summary>
    [Fact]
    public async Task NullStoredInANonNullableMember_IsAnError()
    {
        var diags = await Analyze("""
                public static int Initializer() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return Lib.TagSeven(new Tag { S = q! }); }
                public static int With() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return Lib.TagSeven(new Tag { S = new Square(1) } with { S = q! }); }
                public static int StoredFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); return Lib.TagSeven(new Tag { S = new Square(n) }); }
                public static int WithTested(Square? q) { Spec.Ensures<int>(r => r == 7, "x"); return q is null ? 7 : Lib.TagSeven(new Tag { S = new Square(2) } with { S = q }); }
            """);
        AssertRefused(diags, ["App.Initializer", "App.With"]);
        AssertProved(diags, ["App.StoredFresh", "App.WithTested"]);
        AssertRefused(diags, ["Pair..ctor"], "parameter 'S' of the constructor of 'Pair'");
    }

    /// <summary>The elements of a collection expression and of a tuple.</summary>
    [Fact]
    public async Task NullElementOfANonNullableElementType_IsAnError()
    {
        var diags = await Analyze("""
                public static int Expression() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; ImmutableList<Square> xs = [q!]; return Lib.First(xs); }
                public static int Tuple() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return Lib.TupleSeven((q!, 1)); }
                public static int FreshExpression(int n) { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square> xs = [new Square(n)]; return Lib.First(xs); }
                public static int FreshTuple(int n) { Spec.Ensures<int>(r => r == 7, "x"); return Lib.TupleSeven((new Square(n), n)); }
            """);
        AssertRefused(diags, ["App.Expression", "App.Tuple"]);
        AssertProved(diags, ["App.FreshExpression", "App.FreshTuple"]);
    }

    /// <summary>
    /// A value used as a type that differs only in the nullable annotations of its parts (C# warns, CS8620, and <c>!</c>
    /// silences it) keeps its parts: each part the target type says is not null must be proved not null, for an argument
    /// and for a return.
    /// </summary>
    [Fact]
    public async Task NullPartOfAValueWhoseTypeSaysItIsNotNull_IsAnError()
    {
        var diags = await Analyze("""
                public static int Boxed() { Spec.Ensures<int>(r => r == 7, "x"); var b = new Box<Square?>(null); return Lib.BoxSeven(b!); }
                public static int Listed() { Spec.Ensures<int>(r => r == 7, "x"); var xs = ImmutableList<Square?>.Empty.Add(null); return Lib.First(xs!); }
                public static int Paired() { Spec.Ensures<int>(r => r == 7, "x"); (Square?, int) t = (null, 1); return Lib.TupleSeven(t!); }
                public static Box<Square> Returned() { var b = new Box<Square?>(null); return b!; }
                public static int AddedRange(ImmutableList<Square?> xs) { Spec.Requires(xs.Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return Lib.First(ImmutableList<Square>.Empty.AddRange(xs!)); }
                public static int BoxedFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); var b = new Box<Square?>(new Square(n)); return Lib.BoxSeven(b!); }
                public static int ListedFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); var xs = ImmutableList<Square?>.Empty.Add(new Square(n)); return Lib.First(xs!); }
            """);
        AssertRefused(diags, ["App.Boxed", "App.Listed", "App.Paired", "App.AddedRange", "App.Returned"], "but it is used as a");
        AssertProved(diags, ["App.BoxedFresh", "App.ListedFresh"]);
    }

    /// <summary>
    /// After <c>x!</c> C#'s null-state analysis takes <c>x</c> as not null, so a null silenced once is carried by the
    /// variable it is in, and by each variable it is copied to: passing any of them is checked like passing <c>x!</c>.
    /// </summary>
    [Fact]
    public async Task NullCarriedByAVariableAfterItWasSilenced_IsAnError()
    {
        var diags = await Analyze("""
                public static int Copied() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square>? xs = null; var ys = xs!; return Lib.First(ys); }
                public static int Reused(ImmutableList<Square>? xs, int n) { Spec.Requires(n > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); object o = xs!; return Lib.First(xs); }
                public static int Deconstructed() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square>? xs = null; var (ys, k) = (xs!, 1); return Lib.First(ys); }
                public static int Matched() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square>? xs = null; return xs! is var ys ? Lib.First(ys) : 7; }
                public static ImmutableList<Square> Assigned() { ImmutableList<Square> ys; return ys = null!; }
                public static int CopiedFresh(int n) { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square>? xs = ImmutableList<Square>.Empty.Add(new Square(n)); var ys = xs; return Lib.First(ys); }
            """);
        AssertRefused(diags, ["App.Copied", "App.Reused", "App.Deconstructed", "App.Matched"]);
        AssertRefused(diags, ["App.Assigned"], "is not nullable, and every caller relies on that");
        AssertProved(diags, ["App.CopiedFresh"]);
    }

    /// <summary>
    /// The model has no null of its own for an <c>IReadOnlyList</c>, so the goal is set only where the code can give null:
    /// here through one side of <c>?:</c>, into a variable C# takes as not null.
    /// </summary>
    [Fact]
    public async Task NullCarriedThroughABranch_IsAnError()
    {
        var diags = await Analyze("""
                public static int Branch(bool b, System.Collections.Generic.IReadOnlyList<int> x) { var q = b ? x : null!; return Things.Take(q); }
                public static int Sound(bool b, System.Collections.Generic.IReadOnlyList<int> x, System.Collections.Generic.IReadOnlyList<int> y) { var q = b ? x : y; return Things.Take(q); }
            """, "[Verifiable] public static class Things { public static int Take(System.Collections.Generic.IReadOnlyList<int> t) => 1; }");
        AssertRefused(diags, ["App.Branch"]);
        AssertProved(diags, ["App.Sound"]);
    }

    /// <summary>
    /// Under <c>#nullable disable</c> a parameter's type says nothing about null, and its method does not assume it is not
    /// null (it must test it before it uses it), so a caller may pass null. A caller in such code still has to pass a value
    /// that is not null to a parameter declared where annotations are on.
    /// </summary>
    [Fact]
    public async Task ObliviousParameters_AreNotAssumedNotNull_AndObliviousCallersAreChecked()
    {
        var diags = await Analyze("""
            #nullable disable
                public static int ObliviousCaller() { Spec.Ensures<int>(r => r == 7, "x"); Square q = null; return Lib.Seven(q); }
                public static int ObliviousTested(Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s is null ? 7 : s.Seven(); }
                public static int ObliviousUsed(Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
            #nullable restore
                public static int PassesNull() { Spec.Ensures<int>(r => r == 7, "x"); Square? q = null; return ObliviousTested(q); }
            """);
        AssertRefused(diags, ["App.ObliviousCaller"], "parameter 's' of 'Lib.Seven'");
        AssertRefused(diags, ["App.ObliviousUsed"], "throws when the receiver is null");
        AssertProved(diags, ["App.ObliviousTested", "App.PassesNull"]);
    }

    /// <summary>A framework member that throws ArgumentNullException already has its goal from the manifest: the argument check does not repeat it.</summary>
    [Fact]
    public async Task ANullSourceOfAFrameworkMember_IsReportedOnce()
    {
        var diags = await Analyze("""
                public static int Range() { Spec.Ensures<int>(r => r == 0, "x"); ImmutableList<int>? l = null; _ = ImmutableList.Create(1).AddRange(l!); return 0; }
            """);
        Assert.Single(diags, d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Precondition of App.Range fails", StringComparison.Ordinal));
    }

    /// <summary>
    /// A null made in generic code reaches a type that says it is not null once the type parameter is a non-nullable
    /// reference type: a value of a type parameter is not assumed not null there, so <c>default!</c> given as a <c>T</c> has
    /// the goal (decided where the code is proved, for every type argument), and a <c>default</c> struct that leaves a
    /// <c>T</c> member null is refused. A <c>T</c> that came in as a <c>T</c>, or a <c>T?</c> tested for null, is not null.
    /// </summary>
    [Fact]
    public async Task NullMadeInGenericCode_IsAnError()
    {
        var diags = await Analyze("""
                public static T Get<T>() => default!;
                public static int Constrained<T>() where T : class { Spec.Ensures<int>(r => r == 1, "x"); return Lib.One<T>(default!); }
                public static Box<T> Empty<T>() => new Box<T>(default!);
                public static Sb<T> Made<T>() => default;
                public static (T, int) Paired<T>() => default;
                public static T Id<T>(T a) => a;
                public static T Either<T>(T? m, T d) => m is null ? d : m;
                public static T? Maybe<T>() => default;
                public static int UsesId(Square s) { Spec.Ensures<int>(r => r == 7, "x"); return Lib.Seven(Id(s)); }
                public static int UsesMaybe() { Spec.Ensures<int>(r => r == 1, "x"); return Lib.One<Square?>(Maybe<Square>()); }
            """, "[Verifiable] public readonly record struct Sb<T>(T V);");
        AssertRefused(diags, ["App.Get"], "is not nullable, and every caller relies on that");
        AssertRefused(diags, ["App.Constrained", "App.Empty"]);
        foreach (var method in new[] { "App.Made", "App.Paired" })
        {
            Assert.True(diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
                    d.GetMessage(CultureInfo.InvariantCulture).Contains($"{method} was not checked ('default' leaves", StringComparison.Ordinal)),
                $"{method} was not refused:\n{Show(diags)}");
        }

        AssertProved(diags, ["App.Id", "App.Either", "App.Maybe", "App.UsesId", "App.UsesMaybe"]);
    }

    /// <summary>
    /// A collection's null is modelled, so the goal that it is not null is decided along the code's control flow: a variable
    /// that held null is not null once something else is stored in it on every path (and is refused where one path leaves
    /// the null in it), and a loop keeps it not null when each pass does.
    /// </summary>
    [Fact]
    public async Task ACollectionVariable_IsFollowedThroughTheCode()
    {
        var diags = await Analyze("""
                public static int Reassigned() { Spec.Ensures<int>(r => r >= 0, "x"); ImmutableList<int> a = null!; a = ImmutableList<int>.Empty; return Lib.Size(a); }
                public static int Branches(bool c) { Spec.Ensures<int>(r => r >= 0, "x"); ImmutableList<int>? a = null; if (c) a = ImmutableList<int>.Empty.Add(1); else a = ImmutableList<int>.Empty; return Lib.Size(a); }
                public static int Looped(int n) { Spec.Requires(n >= 0, "n"); Spec.Ensures<int>(r => r >= 0, "x"); var a = ImmutableList<int>.Empty; var i = 0; while (i < n) { Spec.LoopInvariant(i >= 0 && i <= n, "i"); Spec.Decreases(n - i, "n"); a = a.Add(i); i = i + 1; } return Lib.Size(a); }
                public static int LoopedCopy(ImmutableList<int> xs, int n) { Spec.Requires(n >= 0, "n"); Spec.Ensures<int>(r => r >= 0, "x"); var a = xs; var i = 0; while (i < n) { Spec.LoopInvariant(i >= 0 && i <= n, "i"); Spec.Decreases(n - i, "n"); a = a.Add(i); i = i + 1; } return Lib.Size(a); }
                public static int OneBranch(bool c) { Spec.Ensures<int>(r => r >= 0, "x"); ImmutableList<int> a = null!; if (c) a = ImmutableList<int>.Empty; return Lib.Size(a); }
                public static int NullableLooped(ImmutableList<int>? m) { Spec.Ensures<int>(r => r >= 0, "x"); ImmutableList<int>? a = m; var i = 0; while (i < 3) { Spec.LoopInvariant(i >= 0 && i <= 3, "i"); Spec.Decreases(3 - i, "n"); if (i == 2) a = null; i = i + 1; } return a is null ? 0 : Lib.Size(a); }
                public static int LoopedNull(int n) { Spec.Requires(n >= 0, "n"); Spec.Ensures<int>(r => r >= 0, "x"); var a = ImmutableList<int>.Empty; var i = 0; while (i < n) { Spec.LoopInvariant(i >= 0 && i <= n, "i"); Spec.Decreases(n - i, "n"); a = i > 2 ? null! : a.Add(i); i = i + 1; } return Lib.Size(a); }
            """);
        AssertProved(diags, ["App.Reassigned", "App.Branches", "App.Looped", "App.LoopedCopy", "App.NullableLooped"]);
        AssertRefused(diags, ["App.OneBranch"]);
        Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("App.LoopedNull", StringComparison.Ordinal)),
            $"App.LoopedNull was not refused:\n{Show(diags)}");
    }

    /// <summary>
    /// ng07, ng08: a property or recursive pattern (<c>{ Count: &lt; 1 }</c>, <c>{ }</c>, <c>{ Count: var n }</c>) and a
    /// nested one (<c>{ Items.Count: &lt; 1 }</c>) fail on a null collection, as C# tests for null first; each "wrong"
    /// method was proved to return true for a null one. ng18: a pattern that tests for null proves the value is not null.
    /// </summary>
    [Fact]
    public async Task APatternOnANullCollection_TestsForNull()
    {
        var diags = await Analyze("""
                public static bool Count(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs is { Count: < 1 }; }
                public static bool Empty(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs is { IsEmpty: false }; }
                public static bool Dict(ImmutableDictionary<int, int>? d) { Spec.Requires(d is null, "n"); Spec.Ensures<bool>(r => r, "x"); return d is { Count: < 1 }; }
                public static bool Set(ImmutableHashSet<int>? d) { Spec.Requires(d is null, "n"); Spec.Ensures<bool>(r => r, "x"); return d is { Count: not 3 }; }
                public static bool Nested(Shelf s) { Spec.Requires(s.Items is null, "n"); Spec.Ensures<bool>(r => r, "x"); return s is { Items.Count: < 1 }; }
                public static bool NotNull(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs is { }; }
                public static bool NotNot(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return !(xs is not { }); }
                public static bool Arm(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs switch { { Count: < 1 } => true, _ => false }; }
                public static bool Either(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs is not null || xs is { }; }
                public static bool Bound(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); var c = xs is { Count: var n } ? n : 5; return c < 1; }
                public static bool Var(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs is var v && v is { Count: < 1 }; }
                public static bool Or(ImmutableList<int>? xs) { Spec.Requires(xs is null, "n"); Spec.Ensures<bool>(r => r, "x"); return xs is { IsEmpty: true } or { IsEmpty: false }; }
                public static int Guarded(ImmutableList<int>? xs) { Spec.Ensures<int>(r => r >= 0, "x"); return xs is { Count: < 1 } ? 0 : xs is null ? 1 : xs.Count; }
                public static int Bind(Shelf s) { return s.Items is { } m ? Lib.Size(m) : 0; }
                public static int NonEmpty(ImmutableList<int>? m) { return m is { Count: > 0 } ? Lib.Size(m) : 0; }
            """, "[Verifiable] public sealed record Shelf(ImmutableList<int>? Items);");
        AssertRefused(diags, ["App.Count", "App.Empty", "App.Dict", "App.Set", "App.Nested", "App.NotNull", "App.NotNot", "App.Arm", "App.Either", "App.Bound", "App.Var", "App.Or"],
            "Postcondition of");
        AssertProved(diags, ["App.Guarded", "App.Bind", "App.NonEmpty"]);
    }

    /// <summary>
    /// ng02, ng04, ng13, ng16: generic code is proved as if the values of a type parameter whose constraint is not nullable
    /// (<c>T : Shape</c>) are not null, so a nullable type argument for it is refused where it is given (a method, a
    /// constructor, a type argument inferred from a collection, ng21: a type whose operator or conversion is used, so any
    /// value of such a type); where the constraint allows null (<c>T : Shape?</c>), the
    /// generic code itself is refused when it relies on a value not being null (an argument, a receiver). Each "wrong" method threw
    /// NullReferenceException at run time and was proved before. A value of such a type parameter converted to its
    /// constraint (<c>Shape s = x</c>) is not null where the value is not.
    /// </summary>
    [Fact]
    public async Task ANullableTypeArgument_ForATypeParameterThatIsNotNullable_IsAnError()
    {
        var diags = await Analyze("""
                public static int Method() { Spec.Ensures<int>(r => r == 7, "x"); return Generic.Seven<Shape?>(null); }
                public static int Passed() { Spec.Ensures<int>(r => r == 7, "x"); return Generic.Passes<Shape?>(null); }
                public static int Constructed() { Spec.Ensures<int>(r => r == 7, "x"); return new Held<Shape?>(null).F(); }
                public static int Inferred() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Shape?> xs = [null]; return Generic.FirstSeven(xs); }
                public static int Given() { Spec.Ensures<int>(r => r == 7, "x"); return Generic.Seven(new Shape(1)); }
                public static int Converted() { Spec.Ensures<int>(r => r == 7, "x"); return Generic.Converts(new Shape(1)); }
                public static int Tested() { Spec.Ensures<int>(r => r == 0, "x"); return Generic.Tests<Shape?>(null); }
                public static int Counted() { Spec.Ensures<int>(r => r >= 0, "x"); ImmutableList<Square?> xs = [null]; return Lib.Size(xs.Select(x => 1).ToImmutableList()) + Generic.Count(xs); }
                public static string? Unconstrained() => Generic.Id<string?>(null);
                public static bool NullString(string? s) => Generic.Kept<string?>(s);
                public static int Added(Held<Shape?> h) { Spec.Requires(h is not null, "h"); Spec.Ensures<int>(r => r == 7, "x"); return h + 0; }
                public static int Converted2(Held<Shape?> h) { Spec.Requires(h is not null, "h"); Spec.Ensures<int>(r => r == 7, "x"); int n = h; return n; }
            """, """
                [Verifiable] public record Shape(int Size) { public int Seven() => 7; }
                [Verifiable] public sealed record Held<T>(T V) where T : Shape
                {
                    public int F() { Spec.Ensures<int>(r => r == 7, "x"); return V.Seven(); }
                    public static int operator +(Held<T> a, int b) { Spec.Requires(a is not null && b == 0, "a"); Spec.Ensures<int>(r => r == 7, "x"); return a.V.Seven() + b; }
                    public static implicit operator int(Held<T> a) { Spec.Requires(a is not null, "a"); Spec.Ensures<int>(r => r == 7, "x"); return a.V.Seven(); }
                }
                [Verifiable] public static class Shapes { public static int Seven(Shape s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); } }
                [Verifiable] public static class Generic
                {
                    public static int Seven<T>(T x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return x.Seven(); }
                    public static int Passes<T>(T x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return Shapes.Seven(x); }
                    public static int FirstSeven<T>(ImmutableList<T> xs) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return xs.Count > 0 ? xs[0].Seven() : 7; }
                    public static int Converts<T>(T x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); Shape s = x; return Shapes.Seven(s); }
                    public static int Silenced<T>(T x) where T : Shape? { Spec.Ensures<int>(r => r == 7, "x"); return Shapes.Seven(x!); }
                    public static int Receiver<T>(T x) where T : Shape? { Spec.Ensures<int>(r => r == 7, "x"); return x!.Seven(); }
                    public static int TestedReceiver<T>(T x) where T : Shape? { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); return x is null ? 0 : x.Seven(); }
                    public static int Tests<T>(T x) where T : Shape? { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); return x is null ? 0 : Shapes.Seven(x); }
                    public static int Count<T>(ImmutableList<T> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return xs.Count; }
                    public static T Id<T>(T a) => a;
                    public static int Defaulted<T>() where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); T t = default!; return t.Seven(); }
                    public static int UpcastRead<T>(T x) where T : Shape { Spec.Ensures<int>(r => r >= 0, "x"); Shape b = x; return b.Size >= 0 ? 1 : 0; }
                    public static bool Kept<T>(T a) where T : notnull => a is null;
                }
                """);
        foreach (var method in new[] { "App.Method", "App.Passed", "App.Constructed", "App.Inferred", "App.Added", "App.Converted2" })
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains($"{method}:", StringComparison.Ordinal) &&
                    d.GetMessage(CultureInfo.InvariantCulture).Contains("may be null, but it is given for the type parameter", StringComparison.Ordinal)),
                $"{method} was not refused:\n{Show(diags)}");
        }

        AssertRefused(diags, ["Generic.Silenced"]);
        AssertRefused(diags, ["Generic.Receiver", "Generic.Defaulted"], "throws when the receiver is null");
        AssertProved(diags, ["App.Given", "App.Converted", "App.Tested", "App.Counted", "App.Unconstrained", "App.NullString", "Generic.Seven", "Generic.Passes", "Generic.FirstSeven", "Generic.Converts", "Generic.Tests", "Generic.TestedReceiver", "Generic.Count", "Generic.UpcastRead", "Held.F"]);
    }

    private static void AssertForgedByObliviousCode(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        foreach (var method in methods)
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains(method, StringComparison.Ordinal) &&
                    d.GetMessage(CultureInfo.InvariantCulture).Contains("is declared where nullable annotations are off", StringComparison.Ordinal)),
                $"{method} was not refused:\n{Show(diags)}");
        }
    }

    /// <summary>
    /// ng40, ng45: a value of a type parameter is not taken as not null on what C#'s analysis says of it. A generic member
    /// declared under <c>#nullable disable</c>, used with a type argument that is not nullable, gives what C# calls a
    /// non-null <c>T</c> (or a list of them), though it returns null; its use is refused, as a receiver, converted to its
    /// constraint, as an element, as a return, and with a concrete type argument. An <c>[AllowNull]</c> parameter may be
    /// null in the method that has one, and may be given null. Each refused method threw NullReferenceException and was
    /// proved before. What a verified method returns, an element of a list of <c>T</c> and a field of a record of
    /// <c>T</c> are still known not to be null.
    /// </summary>
    [Fact]
    public async Task ATypeParameterValue_IsNotNullOnlyWhereTheModelKnowsIt()
    {
        var diags = await Analyze("""
                public static int Concrete() { Spec.Ensures<int>(r => r == 7, "x"); var xs = Old.List<Shape>(); return xs.Count > 0 ? xs[0].Seven() : 7; }
                public static int AllowedShape([System.Diagnostics.CodeAnalysis.AllowNull] Shape s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
                public static int GivesNull() { Spec.Ensures<int>(r => r == 0, "x"); return Gen.AllowedTested<Shape>(null); }
            """, """
                [Verifiable] public record Shape(int Size) { public int Seven() => 7; }
                [Verifiable] public sealed record TBox<T>(T Value) where T : Shape;
                #nullable disable
                [Verifiable] public static class Old
                {
                    public static T Get<T>() where T : Shape => default;
                    public static ImmutableList<T> List<T>() where T : Shape => ImmutableList<T>.Empty.Add(default);
                }
                #nullable enable
                [Verifiable] public static class Gen
                {
                    public static int Received<T>() where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); T t = Old.Get<T>(); return t.Seven(); }
                    public static int Upcast<T>() where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); Shape s = Old.Get<T>(); return s.Seven(); }
                    public static int Element<T>() where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); var xs = Old.List<T>(); return xs.Count > 0 ? xs[0].Seven() : 7; }
                    public static T Passed<T>() where T : Shape => Old.Get<T>();
                    public static int Allowed<T>([System.Diagnostics.CodeAnalysis.AllowNull] T x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return x.Seven(); }
                    public static int AllowedTested<T>([System.Diagnostics.CodeAnalysis.AllowNull] T x) where T : Shape { Spec.Ensures<int>(r => r == 7 || r == 0, "x"); return x is null ? 0 : x.Seven(); }
                    public static T Same<T>(T x) where T : Shape { if (x.Size > 100) { return x; } return x; }
                    public static int Returned<T>(T x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return Same(x).Seven(); }
                    public static int OwnElement<T>(ImmutableList<T> xs) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return xs.Count > 0 ? xs[0].Seven() : 7; }
                    public static int Field<T>(TBox<T> b) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
                    public static int Copied<T>(T x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); T y = x; Shape s = y; return s.Seven(); }
                }
                """);
        AssertForgedByObliviousCode(diags, ["Gen.Received", "Gen.Upcast", "Gen.Element", "Gen.Passed", "App.Concrete"]);
        AssertRefused(diags, ["Gen.Allowed", "App.AllowedShape"], "throws when the receiver is null");
        AssertProved(diags, ["Gen.AllowedTested", "App.GivesNull", "Gen.Same", "Gen.Returned", "Gen.OwnElement", "Gen.Field", "Gen.Copied"]);
    }

    /// <summary>
    /// ng46: the same with the generic member in another assembly built without nullable annotations, from its metadata
    /// and from its source.
    /// </summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task AGenericMemberOfAnObliviousAssembly_GivesNoNotNullValue(string setup)
    {
        const string library = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace OL;
            [Verifiable] public record OShape(int Size) { public int Seven() => 7; }
            [Verifiable] public static class Obl
            {
                public static T Get<T>() where T : OShape => default;
                public static ImmutableList<T> List<T>() where T : OShape => ImmutableList<T>.Empty.Add(default);
            }
            """;
        const string caller = """
            using Verifiable.Contracts;
            using OL;
            [Verifiable] public static class App
            {
                public static int Received<T>() where T : OShape { Spec.Ensures<int>(r => r == 7, "x"); T t = Obl.Get<T>(); return t.Seven(); }
                public static int Upcast<T>() where T : OShape { Spec.Ensures<int>(r => r == 7, "x"); OShape s = Obl.Get<T>(); return s.Seven(); }
                public static int Element<T>() where T : OShape { Spec.Ensures<int>(r => r == 7, "x"); var xs = Obl.List<T>(); return xs.Count > 0 ? xs[0].Seven() : 7; }
                public static int Concrete() { Spec.Ensures<int>(r => r == 7, "x"); return Obl.Get<OShape>().Seven(); }
                public static int Own<T>(T x) where T : OShape { Spec.Ensures<int>(r => r == 7, "x"); return x.Seven(); }
            }
            """;
        Func<CSharpCompilationOptions, CSharpCompilationOptions> oblivious = o => o.WithNullableContextOptions(NullableContextOptions.Disable);
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibrarySourceReference(library, "OblLib", configure: oblivious)
            : AnalyzerTestHarness.CompileLibraryReference(library, "OblLib", buildProperties: null, generators: null, configure: oblivious);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, [reference], buildProperties: null, extraGenerators: null, Analyzers());
        AssertForgedByObliviousCode(diags, ["App.Received", "App.Upcast", "App.Element", "App.Concrete"]);
        AssertProved(diags, ["App.Own"]);
    }

    /// <summary>
    /// ng53, ng54: a not-null rule comes from a type only where its annotation at that position says not null. A member
    /// declared where annotations are off gives an <c>ImmutableList&lt;Square&gt;</c> whose <c>Square</c> says nothing of
    /// null (C# still calls an element read from it not null), a <c>Box&lt;Square&gt;</c> whose field may be null, and a
    /// tuple whose element may be. Each refused method threw NullReferenceException and was proved before: as an element,
    /// in a local of the annotated type, in a <c>foreach</c>, after <c>First</c>, as a field and as a tuple element.
    /// </summary>
    [Fact]
    public async Task AnObliviousTypeArgument_GivesNoNotNullElement()
    {
        var diags = await Analyze("""
                public static int Element() { Spec.Ensures<int>(r => r == 7, "x"); var l = Obl.List(2); return l[0].Seven(); }
                public static int TypedLocal() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square> l = Obl.List(2); return l[0].Seven(); }
                public static int Each() { Spec.Ensures<int>(r => r >= 0, "x"); var t = 0; foreach (var s in Obl.List(2)) { Spec.LoopInvariant(t >= 0 && t <= 1000, "t"); t = s.Seven() > 0 ? 1 : 0; } return t; }
                public static int First() { Spec.Ensures<int>(r => r == 7, "x"); return Obl.List(2).First().Seven(); }
                public static int Field() { Spec.Ensures<int>(r => r == 7, "x"); return Obl.MakeBox().Value.Seven(); }
                public static int Tuple() { Spec.Ensures<int>(r => r == 7, "x"); return Obl.Pair().Item1.Seven(); }
                public static int Tested() { Spec.Ensures<int>(r => r == 7, "x"); var l = Obl.List(2); return l[0] is { } s ? s.Seven() : 7; }
                public static int Annotated(ImmutableList<Square> l) { Spec.Requires(l.Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return l[0].Seven(); }
            """, """
                #nullable disable
                [Verifiable] public static class Obl
                {
                    public static ImmutableList<Square> List(int n)
                    {
                        Spec.Requires(n >= 0 && n < 10, "n");
                        Spec.Ensures<ImmutableList<Square>>(r => r is not null && r.Count == n + 1, "c");
                        var acc = ImmutableList<Square>.Empty.Add(null);
                        for (int i = 0; i < n; i++) { Spec.LoopInvariant(acc is not null && i >= 0 && i <= n && acc.Count == i + 1, "i"); Spec.Decreases(n - i, "d"); acc = acc.Add(new Square(i)); }
                        return acc;
                    }
                    public static Box<Square> MakeBox() { Spec.Ensures<Box<Square>>(r => r is not null, "c"); return new Box<Square>(null); }
                    public static (Square, int) Pair() => (null, 1);
                }
                #nullable enable
                """);
        AssertRefused(diags, ["App.Element", "App.TypedLocal", "App.Each", "App.First", "App.Field", "App.Tuple"], "throws when the receiver is null");
        AssertProved(diags, ["App.Tested", "App.Annotated"]);
    }

    /// <summary>
    /// The #268 audit: an immutable collection that code without annotations gives may be null, and C#'s analysis says it
    /// is not. Its Count, a member called on it, a foreach over it and a query over it were not checked, since the receiver
    /// and the source were checked only where they looked nullable. Each throws NullReferenceException.
    /// </summary>
    [Fact]
    public async Task AnObliviousCollection_IsCheckedWhereItIsRead()
    {
        var diags = await Analyze("""
                public static int Counted() { Spec.Ensures<int>(r => r >= -1, "x"); return Nob.Coll().Count; }
                public static bool Searched() => Nob.Coll().Contains(1);
                public static int Walked() { Spec.Ensures<int>(r => r >= 0, "x"); var t = 0; foreach (var x in Nob.Coll()) { Spec.LoopInvariant(t >= 0 && t <= 1, "t"); t = x > 0 ? 1 : 0; } return t; }
                public static bool Queried() => Nob.Coll().Any(x => x > 0);
                public static int Tested() { Spec.Ensures<int>(r => r >= 0, "x"); var c = Nob.Coll(); return c is null ? 0 : c.Count; }
            """, """
                #nullable disable
                [Verifiable] public static class Nob { public static ImmutableList<int> Coll() => null; }
                #nullable enable
                """);
        AssertRefused(diags, ["App.Counted", "App.Searched"], "throws when the receiver is null");
        AssertRefused(diags, ["App.Walked"], "throws when it is null");
        AssertRefused(diags, ["App.Queried"]);
        AssertProved(diags, ["App.Tested"]);
    }

    /// <summary>
    /// The AccountingApp sample: an [Invariant] that reads a collection field (<c>Lines.Count &gt;= 2</c>) is assumed of
    /// each element a contract reads, and the receiver it reads is not checked again there. The rule is proved where a
    /// value of the type is made, so a value whose collection is null cannot be made (Made is refused).
    /// </summary>
    [Fact]
    public async Task ATypeRuleAssumedOfAnElement_IsNotCheckedAgain()
    {
        var diags = await Analyze("", """
                [Verifiable] public readonly record struct Line(int A);
                [Verifiable] public readonly record struct Entry(int Id, ImmutableList<Line> Lines)
                {
                    [Invariant("two")] public bool Two() => Lines.Count >= 2;
                }
                [Verifiable] public static class Journal
                {
                    public static int Find(ImmutableList<Entry> journal, int id)
                    {
                        Spec.Ensures<int>(r => r >= -1 && r < journal.Count, "a");
                        Spec.Ensures<int>(r => (r == -1 || journal[r].Id == id) && Spec.ForAll(0, journal.Count, k => journal[k].Id != id || (r != -1 && k >= r)), "b");
                        var i = 0;
                        while (i < journal.Count)
                        {
                            Spec.LoopInvariant(i >= 0 && i <= journal.Count && Spec.ForAll(0, i, k => journal[k].Id != id), "i");
                            Spec.Decreases(journal.Count - i, "d");
                            if (journal[i].Id == id) return i;
                            i = i + 1;
                        }
                        return -1;
                    }
                    public static Entry Made() => new Entry(1, Nob.Coll());
                }
                #nullable disable
                [Verifiable] public static class Nob { public static ImmutableList<Line> Coll() => null; }
                #nullable enable
                """);
        AssertRefused(diags, ["Journal.Made"]);
        AssertProved(diags, ["Journal.Find"]);
    }

    /// <summary>
    /// The #268 audit: a part of a type parameter's type in a value used as a type that differs only in its annotations
    /// (<c>(T?, int)</c> as <c>(T, int)</c>, <c>ImmutableList&lt;T?&gt;</c> as <c>ImmutableList&lt;T&gt;</c>, silenced with
    /// <c>!</c>) is read as not null by the method given it, so it has the goal like a part of a class type.
    /// </summary>
    [Fact]
    public async Task ATypeParameterPart_HasTheNotNullGoal()
    {
        var diags = await Analyze("", """
                [Verifiable] public record Shape(int Size) { public int Seven() => 7; }
                [Verifiable] public static class Parts
                {
                    public static int Take<T>((T, int) p) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return p.Item1.Seven(); }
                    public static int GiveTuple<T>(T? x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); (T?, int) v = (x, 1); return Take<T>(v!); }
                    public static int TakeList<T>(ImmutableList<T> xs) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return xs.Count > 0 ? xs[0].Seven() : 7; }
                    public static int GiveList<T>(T? x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<T?> v = ImmutableList.Create(x); return TakeList<T>(v!); }
                    public static int GiveTested<T>(T? x) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return x is null ? 7 : Take<T>((x, 1)); }
                }
                """);
        AssertRefused(diags, ["Parts.GiveTuple", "Parts.GiveList"], "must be non-null");
        AssertProved(diags, ["Parts.Take", "Parts.TakeList", "Parts.GiveTested"]);
    }

    /// <summary>ng53: the same with the member in another assembly built without nullable annotations, from its metadata and from its source.</summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task AnObliviousTypeArgumentOfAnotherAssembly_GivesNoNotNullElement(string setup)
    {
        const string library = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace OL;
            [Verifiable] public sealed record OSquare(int Size) { public int Seven() => 7; }
            [Verifiable] public sealed record OBox<T>(T Value);
            [Verifiable] public static class Obl
            {
                public static ImmutableList<OSquare> List(int n)
                {
                    Spec.Requires(n >= 0 && n < 10, "n");
                    Spec.Ensures<ImmutableList<OSquare>>(r => r is not null && r.Count == n + 1, "c");
                    var acc = ImmutableList<OSquare>.Empty.Add(null);
                    for (int i = 0; i < n; i++) { Spec.LoopInvariant(acc is not null && i >= 0 && i <= n && acc.Count == i + 1, "i"); Spec.Decreases(n - i, "d"); acc = acc.Add(new OSquare(i)); }
                    return acc;
                }
                public static OBox<OSquare> MakeBox() { Spec.Ensures<OBox<OSquare>>(r => r is not null, "c"); return new OBox<OSquare>(null); }
            }
            """;
        const string caller = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            using OL;
            [Verifiable] public static class App
            {
                public static int Element() { Spec.Ensures<int>(r => r == 7, "x"); var l = Obl.List(2); return l[0].Seven(); }
                public static int TypedLocal() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<OSquare> l = Obl.List(2); return l[0].Seven(); }
                public static int Field() { Spec.Ensures<int>(r => r == 7, "x"); return Obl.MakeBox().Value.Seven(); }
                public static int Tested() { Spec.Ensures<int>(r => r == 7, "x"); var l = Obl.List(2); return l[0] is { } s ? s.Seven() : 7; }
            }
            """;
        Func<CSharpCompilationOptions, CSharpCompilationOptions> oblivious = o => o.WithNullableContextOptions(NullableContextOptions.Disable);
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.CompileLibrarySourceReference(library, "OblListLib", configure: oblivious)
            : AnalyzerTestHarness.CompileLibraryReference(library, "OblListLib", buildProperties: null, generators: null, configure: oblivious);
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, [reference], buildProperties: null, extraGenerators: null, Analyzers());
        AssertRefused(diags, ["App.Element", "App.TypedLocal", "App.Field"], "throws when the receiver is null");
        AssertProved(diags, ["App.Tested"]);
    }

    /// <summary>
    /// ng55, ng56: what a lambda returns where its delegate's return type says not null has the goal that it is not null,
    /// proved in the lambda's body, whatever the code that gives it looks like: <c>(Square)null!</c>,
    /// <c>default(Square)!</c>, a conditional with one, and a <c>default(T)!</c>. Each refused method threw
    /// NullReferenceException and was proved before. A lambda that returns its parameter, an element of a list whose
    /// type says it is not null, or a new object is proved.
    /// </summary>
    [Fact]
    public async Task ALambdaResult_HasTheNotNullGoal()
    {
        var diags = await Analyze("""
                public static int CastNull(ImmutableList<int> xs) { Spec.Ensures<int>(r => r == 7, "x"); var ts = xs.Select(i => (Square)null!).ToImmutableList(); return ts.Count > 0 ? ts[0].Seven() : 7; }
                public static int Default(ImmutableList<int> xs) { Spec.Ensures<int>(r => r == 7, "x"); var ts = xs.Select(i => default(Square)!).ToImmutableList(); return ts.Count > 0 ? ts[0].Seven() : 7; }
                public static int Conditional(ImmutableList<int> xs) { Spec.Ensures<int>(r => r == 7, "x"); var ts = xs.Select(i => i > 0 ? default(Square)! : new Square(1)).ToImmutableList(); return ts.Count > 0 ? ts[0].Seven() : 7; }
                public static int Same(ImmutableList<Square> xs) { Spec.Ensures<int>(r => r == 7, "x"); var ts = xs.Select(s => s).ToImmutableList(); return ts.Count > 0 ? ts[0].Seven() : 7; }
                public static int Made(ImmutableList<int> xs) { Spec.Ensures<int>(r => r == 7, "x"); var ts = xs.Select(i => i > 0 ? new Square(i) : new Square(1)).ToImmutableList(); return ts.Count > 0 ? ts[0].Seven() : 7; }
                public static int Filtered(ImmutableList<Square> xs) { Spec.Ensures<int>(r => r == 7, "x"); var ts = xs.Where(s => s.Size > 0).ToImmutableList(); return ts.Count > 0 ? ts[0].Seven() : 7; }
            """, """
                [Verifiable] public record Shape(int Size) { public int Seven() => 7; }
                [Verifiable] public static class Gen
                {
                    public static int First<T>(ImmutableList<T> ts) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return ts.Count > 0 ? ts[0].Seven() : 7; }
                    public static int Default<T>(ImmutableList<int> xs) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return First(xs.Select(i => default(T)!).ToImmutableList()); }
                    public static int Same<T>(ImmutableList<T> xs) where T : Shape { Spec.Ensures<int>(r => r == 7, "x"); return First(xs.Select(x => x).ToImmutableList()); }
                }
                """);
        AssertRefused(diags, ["App.CastNull", "App.Default", "App.Conditional", "Gen.Default"], "lambda");
        AssertProved(diags, ["App.Same", "App.Made", "App.Filtered", "Gen.Same", "Gen.First"]);
    }

    /// <summary>
    /// A value from code where nullable annotations are off (<c>#nullable disable</c>) may be null whatever its type says,
    /// so passing it where a type says it is not null has the goal; so does a lambda's result where the delegate's return
    /// type says it is not null, and a cast that changes what the parts of a value may be.
    /// </summary>
    [Fact]
    public async Task ObliviousValues_LambdaResults_AndCasts_AreChecked()
    {
        var diags = await Analyze("""
            #nullable disable
                public static ImmutableList<int> Coll() => null;
                public static int ObliviousPass() { Spec.Ensures<int>(r => r >= 0, "x"); return Lib.Size(Maybe()); }
            #nullable restore
                public static ImmutableList<int>? Maybe() => null;
                public static int UsesColl() { Spec.Ensures<int>(r => r >= 0, "x"); return Lib.Size(Coll()); }
                public static int Selected() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square?> m = [null]; ImmutableList<Square> xs = m.Select(x => x!).ToImmutableList(); return xs.Count > 0 ? Lib.First(xs) : 7; }
                public static ImmutableList<Square> SelectedParameter(ImmutableList<Square?> m) => m.Select(x => x!).ToImmutableList();
                public static ImmutableList<Square> SelectedSame(ImmutableList<Square> m) => m.Select(x => x).ToImmutableList();
                public static ImmutableList<Square> SelectedNew(ImmutableList<int> m) => m.Select(n => new Square(n)).ToImmutableList();
                public static int CastList() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableList<Square?> m = [null]; return Lib.First((ImmutableList<Square>)(object)m); }
                public static int CastBox() { Spec.Ensures<int>(r => r == 7, "x"); var b = new Box<Square?>(null); return Lib.BoxSeven((Box<Square>)(object)b); }
            """);
        AssertRefused(diags, ["App.ObliviousPass", "App.UsesColl"]);
        AssertRefused(diags, ["App.Selected", "App.SelectedParameter"], "lambda");
        AssertRefused(diags, ["App.CastList", "App.CastBox"], "but it is used as a");
        AssertProved(diags, ["App.SelectedSame", "App.SelectedNew"]);
    }

    /// <summary>
    /// nh16b: an <see langword="init"/> property of a collection type that the object initializer does not set is null, in
    /// another assembly as here.
    /// </summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task AnUnsetInitCollection_IsNull_InAnotherAssembly(string setup)
    {
        const string library = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record K2 { public ImmutableList<int> L { get; init; } }
            [Verifiable] public static class Lib
            {
                public static int Size(ImmutableList<int> xs) { Spec.Ensures<int>(r => r >= 0, "x"); return xs.Count; }
            }
            """;
        const string caller = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int Unset() { Spec.Ensures<int>(r => r >= 0, "x"); return Lib.Size(new K2().L); }
                public static int Set() { Spec.Ensures<int>(r => r >= 0, "x"); return Lib.Size(new K2 { L = ImmutableList<int>.Empty }.L); }
            }
            """;
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.LibraryCompilation(library, "NnaInitLib", buildProperties: null, generators: null, extraReferences: null).ToMetadataReference()
            : AnalyzerTestHarness.CompileLibraryReference(library, "NnaInitLib");
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, [reference], buildProperties: null, extraGenerators: null, Analyzers());
        Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("App.Unset", StringComparison.Ordinal)),
            $"App.Unset was not refused:\n{Show(diags)}");
        AssertProved(diags, ["App.Set"]);
    }

    /// <summary>
    /// #271 item 2 (nn10 of the #254 review): a generic call given a value whose type argument is not nullable gave a Z3 sort
    /// error (VER103) while #268 was in review. The not-null fact of the box's part comes from the model's own null term:
    /// a <c>Box&lt;Square?&gt;</c> that holds a new square may be used as a <c>Box&lt;Square&gt;</c>, one that holds null may not.
    /// </summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task AGenericCallWithANonNullableTypeArgument_IsProved_InAnotherAssembly(string setup)
    {
        const string library = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
            [Verifiable] public sealed record Box<T>(T Value);
            [Verifiable] public static class Lib
            {
                public static T Unwrap<T>(Box<T> b) { Spec.Requires(b is not null, "b"); return b.Value; }
            }
            """;
        const string caller = """
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int Fresh() { Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square>(new Square(1)); return Lib.Unwrap<Square>(b).Seven(); }
                public static int Passed(Box<Square> b) { Spec.Requires(b is not null, "b"); Spec.Ensures<int>(r => r == 7, "x"); return Lib.Unwrap<Square>(b).Seven(); }
                public static int Inferred() { Spec.Ensures<int>(r => r == 1, "x"); Box<Square> b = new Box<Square>(new Square(1)); return Lib.Unwrap(b).Size; }
                public static int Held() { Spec.Ensures<int>(r => r == 7, "x"); Box<Square?> b = new Box<Square?>(new Square(1)); return Lib.Unwrap<Square>(b!).Seven(); }
                public static int Wrong() { Spec.Ensures<int>(r => r == 7, "x"); Box<Square?> b = new Box<Square?>(null); return Lib.Unwrap<Square>(b!).Seven(); }
                public static int WrongSize() { Spec.Ensures<int>(r => r == 2, "Wrong."); Box<Square> b = new Box<Square>(new Square(1)); return Lib.Unwrap(b).Size; }
            }
            """;
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.LibraryCompilation(library, "NnaUnwrapLib", buildProperties: null, generators: null, extraReferences: null).ToMetadataReference()
            : AnalyzerTestHarness.CompileLibraryReference(library, "NnaUnwrapLib");
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, [reference], buildProperties: null, extraGenerators: null, Analyzers());
        Assert.DoesNotContain(diags, d => d.Id == "VER103");
        AssertProved(diags, ["App.Fresh", "App.Passed", "App.Inferred", "App.Held"]);
        AssertRefused(diags, ["App.Wrong"], "may be null");
        AssertRefused(diags, ["App.WrongSize"], "Wrong.");
    }

    /// <summary>
    /// #271 item 3: the contract of a method with an <c>in</c> parameter was not exported, so a caller in another assembly
    /// did not assume its postcondition and failed ("Postcondition of App.In fails"). It is exported now (the method reads
    /// the value the caller passed), and its precondition and the not-null goal of the argument are checked at the call.
    /// </summary>
    [Theory]
    [InlineData("metadata")]
    [InlineData("source")]
    public async Task TheContractOfAMethodWithAnInParameter_IsUsed_InAnotherAssembly(string setup)
    {
        const string library = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
            [Verifiable] public static class Lib
            {
                public static int InSeven(in Square s) { Spec.Ensures<int>(r => r == 7, "x"); return s.Seven(); }
                public static int InFive(in int x) { Spec.Requires(x > 0, "Positive."); Spec.Ensures<int>(r => r == 5, "x"); return 5; }
            }
            """;
        const string caller = """
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int In() { Spec.Ensures<int>(r => r == 7, "x"); Square q = new Square(1); return Lib.InSeven(in q); }
                public static int Value() { Spec.Ensures<int>(r => r == 5, "x"); return Lib.InFive(3); }
                public static int Variable() { Spec.Ensures<int>(r => r == 5, "x"); int v = 3; return Lib.InFive(in v); }
                public static int Wrong() { Spec.Ensures<int>(r => r == 6, "Wrong."); int v = 3; return Lib.InFive(in v); }
                public static int Zero() { Spec.Ensures<int>(r => r == 5, "x"); int v = 0; return Lib.InFive(in v); }
                public static int Null() { Spec.Ensures<int>(r => r == 7, "x"); Square q = null!; return Lib.InSeven(in q); }
            }
            """;
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.LibraryCompilation(library, "NnaInLib", buildProperties: null, generators: null, extraReferences: null).ToMetadataReference()
            : AnalyzerTestHarness.CompileLibraryReference(library, "NnaInLib");
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, [reference], buildProperties: null, extraGenerators: null, Analyzers());
        Assert.DoesNotContain(diags, d => d.Id is "VER006" or "VER211");
        AssertProved(diags, ["App.In", "App.Value", "App.Variable"]);
        AssertRefused(diags, ["App.Wrong"], "Wrong.");
        AssertRefused(diags, ["App.Zero"], "Positive.");
        AssertRefused(diags, ["App.Null"], "parameter 's' of 'Lib.InSeven'");
    }

    /// <summary>
    /// #271 item 4: a <see langword="var"/> local used with <c>!</c> was taken as maybe null from its declared type (C#
    /// declares every <see langword="var"/> local of a reference type nullable). The goal is decided from the model's own null
    /// term, never from C#'s null-state analysis: a local that holds a new object or list proves, one that may hold null does not.
    /// </summary>
    [Fact]
    public async Task AVarLocalUsedWithASuppression_IsDecidedByTheModel()
    {
        var diags = await Analyze("""
                public static int Fresh() { Spec.Ensures<int>(r => r == 7, "x"); var s = new Square(1); return s!.Seven(); }
                public static int FreshPassed() { Spec.Ensures<int>(r => r == 7, "x"); var s = new Square(1); return Lib.Seven(s!); }
                public static int FreshList() { Spec.Ensures<int>(r => r == 1, "x"); var xs = ImmutableList<int>.Empty.Add(1); return xs!.Count; }
                public static int FreshQuery() { Spec.Ensures<int>(r => r >= 0, "x"); var xs = ImmutableList<int>.Empty.Add(1); return xs!.Count(x => x > 0); }
                public static int Tested(int n) { Spec.Ensures<int>(r => r == 7, "x"); var s = Maybe.Square(n); return s is null ? 7 : s!.Seven(); }
                public static int Receiver(int n) { Spec.Ensures<int>(r => r == 7, "x"); var s = Maybe.Square(n); return s!.Seven(); }
                public static int Passed(int n) { Spec.Ensures<int>(r => r == 7, "x"); var s = Maybe.Square(n); return Lib.Seven(s!); }
                public static int List(int n) { Spec.Ensures<int>(r => r >= 0, "x"); var xs = Maybe.List(n); return xs!.Count; }
            """, """
            [Verifiable] public static class Maybe
            {
                public static Square? Square(int n) => n > 0 ? new Square(n) : null;
                public static ImmutableList<int>? List(int n) => n > 0 ? ImmutableList<int>.Empty.Add(n) : null;
            }
            """);
        AssertProved(diags, ["App.Fresh", "App.FreshPassed", "App.FreshList", "App.FreshQuery", "App.Tested"]);
        AssertRefused(diags, ["App.Receiver", "App.List"], "receiver is null");
        AssertRefused(diags, ["App.Passed"]);
    }
}
