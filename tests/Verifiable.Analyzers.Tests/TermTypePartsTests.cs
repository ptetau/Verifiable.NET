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
        [Verifiable] public static class Lib
        {
            public static int Lists(ImmutableList<Square> xs) { Spec.Requires(xs.Count > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return xs[0].Seven(); }
            public static int BoxRead(Box<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
            public static int NRead(Outer.NBox<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.Value.Seven(); }
            public static int BRead(BaseR<Square> b) { Spec.Ensures<int>(r => r == 7, "x"); return b.V.Seven(); }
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
            """);
        AssertProved(diags, [
            "App.IfBox", "App.IfForgiven", "App.IfPass", "App.IfRet", "App.Tern", "App.Coalesce",
            "App.LoopBox", "App.LoopForgiven", "App.LoopPass", "App.LoopRead", "App.LoopParam",
            "App.NLocal", "App.NForgiven", "App.BOk",
        ]);
    }
}
