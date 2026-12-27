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
/// #342: the type of a term records which of the value's parts are known not to be null. The code that reads the value
/// assumes each part its type says is not null, and the check where the value is handed on sets goals only for the parts
/// the term's type does not already say, so a term's type must never say more than was proved. Four places gave a term
/// the declared or target type instead: where branches meet (the first branch's type), a variable carried round a loop
/// (its declared type), a generic type nested in a class (not followed, the target taken on trust), and an upcast (the
/// base class as written). Each let a value whose parts may be null be proved as one whose parts are not.
/// </summary>
public class TermTypePartsTests
{
    private const string Types = """
        [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
        [Verifiable] public sealed record Box<T>(T Value);
        [Verifiable] public static class Outer { public sealed record NBox<T>(T Value); }
        [Verifiable] public record BaseR<T>(T V);
        [Verifiable] public sealed record DerivedR<T>(T V, int K) : BaseR<T>(V);
        [Verifiable] public sealed record Pair<T>(T A, T B);
        [Verifiable] public readonly record struct SPair<T>(T A, T B);
        [Verifiable] public readonly record struct SBox<T>(T Value);
        [Verifiable] public sealed record Two
        {
            public Square A { get; }
            public Box<Square> B { get; }
            public Two(Square a, Box<Square> b) { (A, B) = (a, b); }
        }
        [Verifiable] public sealed record GBox<T>(T Value)
        {
            public T Get => Value;
            public T GetM() => Value;
            public T GetB { get { return Value; } }
            public T GetMB() { return Value; }
        }
        [Verifiable] public static class Lib
        {
            public static int Lists(ImmutableList<Square> xs) { Spec.Requires(xs.Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return xs[0].Seven(); }
            public static int BoxRead(Box<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
            public static int NRead(Outer.NBox<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
            public static int BRead(BaseR<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.V.Seven(); }
            public static int PRead(Pair<Square> p) { Spec.Ensures<int>(r => r == 7, "x"); return p.B.Seven(); }
            public static int SPRead(SPair<Square> p) { Spec.Ensures<int>(r => r == 7, "x"); return p.B.Seven(); }
            public static int SRead(SBox<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
            public static int TRead((Square A, int B) t) { Spec.Ensures<int>(r => r == 7, "x"); return t.A.Seven(); }
            public static int TBoxRead((Box<Square> A, int B) t) { Spec.Ensures<int>(r => r == 7, "x"); return t.A.Value.Seven(); }
            public static int SpanRead(System.ReadOnlySpan<Square> s) { Spec.Requires(s.Length > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return s[0].Seven(); }
            public static int MemoryRead(System.ReadOnlyMemory<Square> s) { Spec.Requires(s.Length > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return s.Span[0].Seven(); }
        }
        """;

    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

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

    private static Task<ImmutableArray<Diagnostic>> AnalyzeWithTypes(string types) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            {{Types}}
            {{types}}
            """, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool Mentions(Diagnostic d, string method)
    {
        var message = d.GetMessage(CultureInfo.InvariantCulture);
        return message.StartsWith(method + " ", StringComparison.Ordinal) || message.Contains($" {method} ", StringComparison.Ordinal) ||
               message.Contains($" {method}:", StringComparison.Ordinal);
    }

    /// <summary>Each method is refuted (VER102) or refused (VER101), never proved.</summary>
    private static void AssertRejected(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        foreach (var method in methods)
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id is "VER101" or "VER102" && Mentions(d, method)),
                $"{method} was proved:\n{Show(diags)}");
        }
    }

    /// <summary>Each method is refuted (VER102) with the goal that a part is not null.</summary>
    private static void AssertPartRefuted(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        foreach (var method in methods)
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id == "VER102" && Mentions(d, method) &&
                                       d.GetMessage(CultureInfo.InvariantCulture).Contains("but it is used as a", StringComparison.Ordinal)),
                $"{method} was not refuted for a part that may be null:\n{Show(diags)}");
        }
    }

    private static void AssertProved(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        foreach (var method in methods)
        {
            Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && Mentions(d, method)),
                $"{method} was refused:\n{Show(diags)}");
        }
    }

    /// <summary>Where branches meet, a part is not null by the variable's type only where it is so on every branch.</summary>
    [Fact]
    public async Task BranchMerge_DoesNotKeepTheFirstBranchsParts()
    {
        var diags = await Analyze("""
                public static int IfBox(bool c) { Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square>(new Square(1)); if (c) { b = new Box<Square?>(null)!; } return Lib.BoxRead(b); }
                public static int IfPass(bool c) { Spec.Ensures<int>(r => r == 7, "x"); var bad = ImmutableList<Square?>.Empty.Add(null); ImmutableList<Square> acc = ImmutableList.Create(new Square(1)); if (c) { acc = bad!; } return Lib.Lists(acc); }
                public static int IfPassElse(bool c) { Spec.Ensures<int>(r => r == 7, "x"); var bad = ImmutableList<Square?>.Empty.Add(null); ImmutableList<Square> acc; if (c) { acc = bad!; } else { acc = ImmutableList.Create(new Square(1)); } return Lib.Lists(acc); }
                public static ImmutableList<Square> IfRet(bool c) { var bad = ImmutableList<Square?>.Empty.Add(null); ImmutableList<Square> acc = ImmutableList.Create(new Square(1)); if (c) { acc = bad!; } return acc; }
                public static int TernGoodFirst(bool c) { Spec.Ensures<int>(r => r == 7, "x"); var bad = ImmutableList<Square?>.Empty.Add(null); ImmutableList<Square> acc = c ? ImmutableList.Create(new Square(1)) : bad!; return Lib.Lists(acc); }
                public static int Coalesce(Box<Square>? x) { Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = x ?? new Box<Square?>(null)!; return Lib.BoxRead(b); }
            """);
        AssertPartRefuted(diags, ["App.IfBox", "App.IfPass", "App.IfPassElse", "App.IfRet", "App.TernGoodFirst"]);
        AssertRejected(diags, ["App.Coalesce"]);
    }

    /// <summary>A variable a loop carries round has, at the loop's head, the parts it had on entry, and each pass must keep them.</summary>
    [Fact]
    public async Task LoopCarriedVariable_DoesNotTakeItsDeclaredParts()
    {
        var diags = await Analyze("""
                public static int LoopBox(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new Box<Square?>(null)!; k--; } return Lib.BoxRead(b); }
                public static int LoopPass(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var bad = ImmutableList<Square?>.Empty.Add(null); ImmutableList<Square> acc = ImmutableList.Create(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); acc = bad!; k--; } if (acc.Count == 0) return 7; return Lib.Lists(acc); }
                public static ImmutableList<Square> LoopRet(int n) { Spec.Requires(n >= 0, "p"); var bad = ImmutableList<Square?>.Empty.Add(null); ImmutableList<Square> acc = ImmutableList.Create(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); acc = bad!; k--; } return acc; }
                public static int LoopParam(Box<Square> b, int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new Box<Square?>(null)!; k--; } return Lib.BoxRead(b); }
                public static int LoopEntry(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square?>(null)!; var k = n; while (k > 0) { Spec.Decreases(k, "k down"); k--; } return Lib.BoxRead(b); }
            """);
        AssertPartRefuted(diags, ["App.LoopBox", "App.LoopPass", "App.LoopRet", "App.LoopParam", "App.LoopEntry"]);
    }

    /// <summary>A generic type nested in a class is followed like any other, and one nested in a generic type has the outer type's arguments as parts.</summary>
    [Fact]
    public async Task NestedGenericType_IsFollowed()
    {
        var diags = await Analyze("""
                public static int NLocal() { Spec.Ensures<int>(r => r == 7, "x"); Outer.NBox<Square> b = new Outer.NBox<Square?>(null)!; return Lib.NRead(b); }
                public static int NRet() { Spec.Ensures<int>(r => r == 7, "x"); return Lib.NRead(Make()); }
                public static Outer.NBox<Square> Make() { Outer.NBox<Square> b = new Outer.NBox<Square?>(null)!; return b; }
            """);
        AssertPartRefuted(diags, ["App.NLocal", "App.Make"]);
    }

    /// <summary>A value seen as its base class has the derived class's arguments as the base class has them.</summary>
    [Fact]
    public async Task Upcast_KeepsTheDerivedValuesParts()
    {
        var diags = await Analyze("""
                public static int BLocal(DerivedR<Square?> d) { Spec.Ensures<int>(r => r == 7, "x"); BaseR<Square> b = d!; return Lib.BRead(b); }
                public static int BLocal2(DerivedR<Square?> d) { Spec.Ensures<int>(r => r == 7, "x"); DerivedR<Square> e = d!; BaseR<Square> b = e; return Lib.BRead(b); }
                public static BaseR<Square> BRet(DerivedR<Square?> d) { BaseR<Square> b = d!; return b; }
            """);
        AssertPartRefuted(diags, ["App.BLocal", "App.BLocal2", "App.BRet"]);
    }

    /// <summary>
    /// #347: a copy made by <c>with</c> has the parts of the value it copies, not those of its static type: a record class's
    /// clone (<c>p with { A = ... }</c>, and <c>p with { }</c>) kept the static type, so a part the copy left as it was could
    /// be null and still be taken as not null. A struct record was refuted already.
    /// </summary>
    [Fact]
    public async Task With_KeepsTheCopiedValuesParts()
    {
        var diags = await Analyze("""
                public static int WithA() { Spec.Ensures<int>(r => r == 7, "x"); Pair<Square> p = new Pair<Square?>(null, null)!; var q = p with { A = new Square(1) }; return Lib.PRead(q); }
                public static int WithNone() { Spec.Ensures<int>(r => r == 7, "x"); Pair<Square> p = new Pair<Square?>(null, null)!; var q = p with { }; return Lib.PRead(q); }
                public static Pair<Square> WithRet(Pair<Square?> p) { Pair<Square> q = p!; return q with { A = new Square(1) }; }
                public static int WithStruct() { Spec.Ensures<int>(r => r == 7, "x"); SPair<Square> p = new SPair<Square?>(null, null)!; var q = p with { A = new Square(1) }; return Lib.SPRead(q); }
            """);
        AssertPartRefuted(diags, ["App.WithA", "App.WithNone", "App.WithRet"]);
        AssertRejected(diags, ["App.WithStruct"]);
    }

    /// <summary>
    /// #347: a member of a generic type read on a value whose parts may be null has the value's type arguments, not those
    /// of the receiver's static type: <c>g.Get</c>, <c>g.GetM()</c> and their block-bodied forms gave a <c>Box&lt;Square&gt;</c>
    /// for a <c>GBox&lt;Box&lt;Square?&gt;&gt;</c> stored in a <c>GBox&lt;Box&lt;Square&gt;&gt;</c>.
    /// </summary>
    [Fact]
    public async Task MemberOfGenericReceiver_HasTheReceiversParts()
    {
        var diags = await Analyze("""
                public static int Prop() { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(null))!; return Lib.BoxRead(g.Get); }
                public static int Meth() { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(null))!; return Lib.BoxRead(g.GetM()); }
                public static int PropBlock() { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(null))!; return Lib.BoxRead(g.GetB); }
                public static int MethBlock() { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(null))!; return Lib.BoxRead(g.GetMB()); }
                public static int PropRead() { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(null))!; return g.Get.Value.Seven(); }
                public static int MethRead() { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(null))!; return g.GetM().Value.Seven(); }
                public static int Param(GBox<Box<Square?>> h) { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = h!; return Lib.BoxRead(g.Get); }
                public static Box<Square> Ret(GBox<Box<Square?>> h) { GBox<Box<Square>> g = h!; return g.GetM(); }
            """);
        AssertPartRefuted(diags, ["App.Prop", "App.Meth", "App.PropBlock", "App.MethBlock", "App.Param", "App.Ret"]);
        AssertRejected(diags, ["App.PropRead", "App.MethRead"]);
    }

    /// <summary>
    /// #347: the payload of a <c>Nullable&lt;T&gt;</c> has the parts of the nullable's own type. Every construction of a
    /// struct shares one sort whatever its annotations, and the payload's type was the first construction's, so an
    /// <c>SBox&lt;Square?&gt;?</c> read after an <c>SBox&lt;Square&gt;?</c> gave an <c>SBox&lt;Square&gt;</c>.
    /// </summary>
    [Fact]
    public async Task NullablePayload_HasTheNullablesParts()
    {
        var diags = await Analyze("""
                public static int Wrap() { Spec.Ensures<int>(r => r == 7, "x"); SBox<Square> s = new SBox<Square?>(null)!; SBox<Square>? n = s; return Lib.SRead(n.Value); }
                public static int WrapNew() { Spec.Ensures<int>(r => r == 7, "x"); SBox<Square> s = new SBox<Square?>(null)!; SBox<Square>? n = new SBox<Square>?(s); return Lib.SRead(n.Value); }
            """);
        AssertPartRefuted(diags, ["App.Wrap", "App.WrapNew"]);
    }

    /// <summary>
    /// #347: the span or memory of an <c>ImmutableArray</c> holds the same items, so an item is not null only where the
    /// array's own element type says so. It took the return type of <c>AsSpan</c> on the static type, so the span of an
    /// <c>ImmutableArray&lt;Square?&gt;</c> stored in an <c>ImmutableArray&lt;Square&gt;</c> was handed on unchecked.
    /// </summary>
    [Fact]
    public async Task SpanOfAnArray_HasTheArraysParts()
    {
        var diags = await Analyze("""
                public static int Span() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableArray<Square> a = ImmutableArray<Square?>.Empty.Add(null)!; return Lib.SpanRead(a.AsSpan()); }
                public static int Memory() { Spec.Ensures<int>(r => r == 7, "x"); ImmutableArray<Square> a = ImmutableArray<Square?>.Empty.Add(null)!; return Lib.MemoryRead(a.AsMemory()); }
                public static int SpanOk(int n) { Spec.Ensures<int>(r => r == 7, "x"); var a = ImmutableArray.Create(new Square(n)); return Lib.SpanRead(a.AsSpan()); }
                public static int MemoryOk(int n) { Spec.Ensures<int>(r => r == 7, "x"); var a = ImmutableArray.Create(new Square(n)); return Lib.MemoryRead(a.AsMemory()); }
            """);
        AssertPartRefuted(diags, ["App.Span", "App.Memory"]);
        AssertProved(diags, ["App.SpanOk", "App.MemoryOk"]);
    }

    /// <summary>
    /// #347: a part of a deconstruction stored in a field or property is checked as an assignment's value is. It was
    /// stored unchecked, while the type of the value it was stored in still said the part is not null, so a null element
    /// of a tuple was handed on as one that is not.
    /// </summary>
    [Fact]
    public async Task DeconstructionIntoAMember_IsCheckedLikeAnAssignment()
    {
        var diags = await Analyze("""
                public static int Pass() { Spec.Ensures<int>(r => r == 7, "x"); Square? s = null; (Square A, int B) t = (new Square(1), 0); (t.A, t.B) = (s!, 1); return Lib.TRead(t); }
                public static int Store() { Spec.Ensures<int>(r => r == 7, "x"); Square? s = null; (Square A, int B) t = (new Square(1), 0); (t.A, t.B) = (s!, 1); return 7; }
                public static int FromTuple((Square? A, int B) u) { Spec.Ensures<int>(r => r == 7, "x"); (Square A, int B) t = (new Square(1), 0); (t.A, t.B) = u!; return Lib.TRead(t); }
                public static int NotWritten((System.Collections.Generic.IReadOnlyList<int>? A, int B) u, System.Collections.Generic.IReadOnlyList<int> x) { Spec.Ensures<int>(r => r == 7, "x"); (System.Collections.Generic.IReadOnlyList<int> A, int B) t = (x, 0); (t.A, t.B) = u; return 7; }
                public static int Nested() { Spec.Ensures<int>(r => r == 7, "x"); (Box<Square> A, int B) t = (new Box<Square>(new Square(1)), 0); (t.A, t.B) = (new Box<Square?>(null)!, 1); return Lib.TBoxRead(t); }
            """);
        AssertRejected(diags, ["App.Pass", "App.Store", "App.FromTuple", "App.Nested"]);
        AssertPartRefuted(diags, ["App.Nested"]);
        // No expression is written for a part of `u`, so nothing rules out a null: the goal is set, and refuted.
        Assert.Contains(diags, d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("App.NotWritten fails", StringComparison.Ordinal));
    }

    /// <summary>
    /// #347 (the over-refusal it noted): the parts of a variable a loop carries round are not null at the loop's head where
    /// its type there says so, as #342 checks on entry and after each pass, so a tuple or a box kept round a loop is read
    /// without a null check of its parts. A pass that stores a part that may be null is still refuted.
    /// </summary>
    [Fact]
    public async Task LoopCarriedParts_AreAssumedAtTheHead()
    {
        var diags = await Analyze("""
                public static int Best(ImmutableList<Square> xs) { Spec.Requires(xs.Count > 0 && xs.Count < 1000, "n"); Spec.Ensures<int>(r => r == 7, "x"); (Square A, int B) best = (xs[0], 0); var i = 1; while (i < xs.Count) { Spec.LoopInvariant(i >= 1 && i <= xs.Count, "i in range"); Spec.Decreases(xs.Count - i, "i up"); if (i % 2 == 0) { best = (xs[i], i); } i++; } return best.A.Seven(); }
                public static int Named(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var best = (A: new Square(1), B: 0); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); if (k == 1) { best = (new Square(k), k); } k--; } return best.A.Seven(); }
                public static int BoxField(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var b = new Box<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); if (k == 1) { b = new Box<Square>(new Square(k)); } k--; } return b.Value.Seven(); }
                public static int StructField(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var b = new SBox<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); if (k == 1) { b = new SBox<Square>(new Square(k)); } k--; } return b.Value.Seven(); }
                public static int Deconstructed(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); (Square A, int B) t = (new Square(1), 0); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); (t.A, t.B) = (new Square(k), k); k--; } return t.A.Seven(); }
            """);
        AssertProved(diags, ["App.Best", "App.Named", "App.BoxField", "App.StructField", "App.Deconstructed"]);

        var bad = await Analyze("""
                public static int TupleNull(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Square? s = null; (Square A, int B) best = (new Square(1), 0); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); if (k == 1) { best = (s!, k); } k--; } return best.A.Seven(); }
                public static int TupleStore(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Square? s = null; (Square A, int B) t = (new Square(1), 0); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); (t.A, t.B) = (s!, k); k--; } return t.A.Seven(); }
                public static int BoxPass(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new Box<Square?>(null)!; k--; } return b.Value.Seven(); }
                public static int BoxEntry(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square?>(null)!; var k = n; while (k > 0) { Spec.Decreases(k, "k down"); k--; } return b.Value.Seven(); }
                public static int StructPass(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); SBox<Square> b = new SBox<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new SBox<Square?>(null)!; k--; } return b.Value.Seven(); }
                public static int TupleBox(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); (Box<Square> A, int B) t = (new Box<Square>(new Square(1)), 0); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); t = (new Box<Square?>(null)!, k); k--; } return t.A.Value.Seven(); }
            """);
        AssertRejected(bad, ["App.TupleNull", "App.TupleStore", "App.BoxPass", "App.BoxEntry", "App.StructPass", "App.TupleBox"]);
    }

    /// <summary>
    /// #347 (review of #351): in a constructor <c>this</c> is not finished. A field not stored yet is null whatever its
    /// type says, and code given the object (a variable, a tuple or a loop that holds it, a call's argument or receiver,
    /// a <c>with</c> copy) takes its type's rules on trust, so such a use is refused. Reading and storing the object's
    /// stored fields, and a chained constructor call, are not.
    /// </summary>
    [Fact]
    public async Task ObjectBeingBuilt_DoesNotEscapeItsConstructor()
    {
        var diags = await AnalyzeWithTypes("""
                [Verifiable] public sealed record HLoop { public Square S { get; } public HLoop(int n) { Spec.Requires(n >= 1 && n <= 3, "p"); var me = this; var k = n; var r = 7; while (k > 0) { Spec.Decreases(k, "k"); r = me.S.Seven(); if (k == 1000) { me = this; } k--; } S = new Square(r); } }
                [Verifiable] public sealed record HTuple { public Square S { get; } public HTuple(int n) { Spec.Requires(n >= 1 && n <= 3, "p"); (HTuple H, int K) t = (this, n); var r = 7; while (t.K > 0) { Spec.Decreases(t.K, "k"); r = t.H.S.Seven(); t = (t.H, t.K - 1); } S = new Square(r); } }
                [Verifiable] public sealed record HPass { public Square S { get; } public HPass(int n) { var me = this; S = new Square(Reader.Read(me)); } }
                [Verifiable] public sealed record HArg { public Square S { get; } public HArg(int n) { S = new Square(n); var r = Reader.ReadArg(this); } }
                [Verifiable] public sealed record HCall { public Square S { get; } public HCall(int n) { var r = Get(); S = new Square(r); } public int Get() { Spec.Ensures<int>(r => r == 7, "x"); return S.Seven(); } }
                [Verifiable] public sealed record HInline { public Square S { get; } public HInline(int n) { var r = GetE(); S = new Square(r); } public int GetE() => S.Seven(); }
                [Verifiable] public sealed record HWith { public Square S { get; } public int K { get; init; } public HWith(int n) { var c = this with { K = 1 }; S = new Square(Reader.ReadWith(c)); } }
                [Verifiable] public static class Reader
                {
                    public static int Read(HPass h) { Spec.Ensures<int>(r => r == 7, "x"); return h.S.Seven(); }
                    public static int ReadArg(HArg h) { Spec.Ensures<int>(r => r == 7, "x"); return h.S.Seven(); }
                    public static int ReadWith(HWith h) { Spec.Ensures<int>(r => r == 7, "x"); return h.S.Seven(); }
                }
                [Verifiable] public sealed record HOk { public Square S { get; } public int N { get; } public HOk(int n) { Spec.Requires(n >= 1 && n <= 3, "p"); Spec.Ensures(N == 7, "seven"); var k = n; var r = 7; while (k > 0) { Spec.Decreases(k, "k"); r = new Square(k).Seven(); k--; } S = new Square(r); N = this.S.Seven(); } }
                [Verifiable] public sealed record HChained(Square S, int N) { public HChained(int n) : this(new Square(n), n > 0 ? n : 1) { } }
                [Verifiable] public sealed record HFields { public Square S { get; } public int N { get; } public HFields(int n) { S = new Square(n); N = S.Seven() + this.S.Seven(); } }
            """);
        foreach (var type in new[] { "HLoop", "HTuple", "HPass", "HArg", "HCall", "HInline", "HWith" })
        {
            Assert.True(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.Id == "VER101" &&
                                       d.GetMessage(CultureInfo.InvariantCulture).Contains($"The constructor of '{type}' uses 'this' as a value", StringComparison.Ordinal)),
                $"{type} was not refused:\n{Show(diags)}");
        }

        foreach (var type in new[] { "HOk", "HChained", "HFields" })
        {
            Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains(type, StringComparison.Ordinal)),
                $"{type} was refused:\n{Show(diags)}");
        }
    }

    /// <summary>The same code with values that have the parts their types say still proves: nothing is refused for being merged, carried or upcast.</summary>
    [Fact]
    public async Task WellTypedMergesLoopsAndUpcasts_AreProved()
    {
        var diags = await Analyze("""
                public static int IfBox(bool c, int n) { Spec.Ensures<int>(r => r == 7, "x"); var b = new Box<Square>(new Square(1)); if (c) { b = new Box<Square>(new Square(n)); } return Lib.BoxRead(b); }
                public static int IfForgiven(bool c, int n) { Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square>(new Square(1)); if (c) { b = new Box<Square?>(new Square(n))!; } return Lib.BoxRead(b); }
                public static int IfPass(bool c, int n) { Spec.Ensures<int>(r => r == 7, "x"); var acc = ImmutableList.Create(new Square(1)); if (c) { acc = acc.Add(new Square(n)); } return Lib.Lists(acc); }
                public static ImmutableList<Square> IfRet(bool c, int n) { var acc = ImmutableList.Create(new Square(1)); if (c) { acc = acc.Add(new Square(n)); } return acc; }
                public static int Tern(bool c, int n) { Spec.Ensures<int>(r => r == 7, "x"); var acc = c ? ImmutableList.Create(new Square(n)) : ImmutableList.Create(new Square(1)); return Lib.Lists(acc); }
                public static int Coalesce(Box<Square>? x, int n) { Spec.Ensures<int>(r => r == 7, "x"); var b = x ?? new Box<Square>(new Square(n)); return Lib.BoxRead(b); }
                public static int LoopBox(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var b = new Box<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new Box<Square>(new Square(k)); k--; } return Lib.BoxRead(b); }
                public static int LoopForgiven(int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); Box<Square> b = new Box<Square>(new Square(1)); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new Box<Square?>(new Square(k))!; k--; } return Lib.BoxRead(b); }
                public static int LoopPass(int n) { Spec.Requires(n >= 0 && n < 1000, "p"); Spec.Ensures<int>(r => r == 7, "x"); var acc = ImmutableList.Create(new Square(1)); var k = n; while (k > 0) { Spec.LoopInvariant(acc.Count > 0, "not empty"); Spec.Decreases(k, "k down"); acc = acc.Add(new Square(k)); k--; } return Lib.Lists(acc); }
                public static int LoopRead(int n) { Spec.Requires(n >= 0 && n < 1000, "p"); Spec.Ensures<int>(r => r == 7, "x"); var acc = ImmutableList.Create(new Square(1)); var k = n; while (k > 0) { Spec.LoopInvariant(acc.Count > 0, "not empty"); Spec.Decreases(k, "k down"); acc = acc.Add(new Square(k)); k--; } return acc[0].Seven(); }
                public static int LoopParam(Box<Square> b, int n) { Spec.Requires(n >= 0, "p"); Spec.Ensures<int>(r => r == 7, "x"); var k = n; while (k > 0) { Spec.Decreases(k, "k down"); b = new Box<Square>(new Square(k)); k--; } return Lib.BoxRead(b); }
                public static int NLocal(int n) { Spec.Ensures<int>(r => r == 7, "x"); Outer.NBox<Square> b = new Outer.NBox<Square>(new Square(n)); return Lib.NRead(b); }
                public static int NForgiven(int n) { Spec.Ensures<int>(r => r == 7, "x"); Outer.NBox<Square> b = new Outer.NBox<Square?>(new Square(n))!; return Lib.NRead(b); }
                public static int BOk(DerivedR<Square> d) { Spec.Ensures<int>(r => r == 7, "x"); BaseR<Square> b = d; return Lib.BRead(b); }
                public static int WithOk(int n) { Spec.Ensures<int>(r => r == 7, "x"); var p = new Pair<Square>(new Square(1), new Square(2)); var q = p with { A = new Square(n) }; return Lib.PRead(q); }
                public static int WithNoneOk(Pair<Square> p) { Spec.Ensures<int>(r => r == 7, "x"); var q = p with { }; return Lib.PRead(q); }
                public static int WithForgiven(int n) { Spec.Ensures<int>(r => r == 7, "x"); Pair<Square> p = new Pair<Square?>(new Square(1), new Square(2))!; var q = p with { A = new Square(n) }; return Lib.PRead(q); }
                public static int WithFills() { Spec.Ensures<int>(r => r == 7, "x"); var p = new Pair<Square?>(null, null); Pair<Square> q = (p with { A = new Square(1), B = new Square(2) })!; return Lib.PRead(q); }
                public static int GetOk(int n) { Spec.Ensures<int>(r => r == 7, "x"); var g = new GBox<Box<Square>>(new Box<Square>(new Square(n))); return Lib.BoxRead(g.Get) + Lib.BoxRead(g.GetM()) + Lib.BoxRead(g.GetB) + Lib.BoxRead(g.GetMB()) - 21; }
                public static int GetParam(GBox<Box<Square>> g) { Spec.Ensures<int>(r => r == 7, "x"); return Lib.BoxRead(g.Get); }
                public static int GetForgiven(int n) { Spec.Ensures<int>(r => r == 7, "x"); GBox<Box<Square>> g = new GBox<Box<Square?>>(new Box<Square?>(new Square(n)))!; return Lib.BoxRead(g.GetM()); }
                public static int WrapOk(int n) { Spec.Ensures<int>(r => r == 7, "x"); SBox<Square>? w = new SBox<Square>(new Square(n)); return Lib.SRead(w.Value); }
                public static int DeconstructOk(int n) { Spec.Ensures<int>(r => r == 7, "x"); (Square A, int B) t = (new Square(1), 0); (t.A, t.B) = (new Square(n), 1); return Lib.TRead(t); }
            """);
        AssertProved(diags, [
            "App.IfBox", "App.IfForgiven", "App.IfPass", "App.IfRet", "App.Tern", "App.Coalesce",
            "App.LoopBox", "App.LoopForgiven", "App.LoopPass", "App.LoopRead", "App.LoopParam",
            "App.NLocal", "App.NForgiven", "App.BOk",
            "App.WithOk", "App.WithNoneOk", "App.WithForgiven", "App.WithFills", "App.GetOk", "App.GetParam", "App.GetForgiven",
            "App.WrapOk", "App.DeconstructOk",
        ]);
        // A constructor that stores its parameters by deconstruction (`(A, B) = (a, b)`) still proves.
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains("Two", StringComparison.Ordinal));
    }
}
