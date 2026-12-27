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
/// #250, the review of #254: more ways a proof relied on code nobody checked. Each "Wrong" method throws, or returns what
/// its contract denies, at run time; each was proved before (a two-project build ran it, see the PR). Up to three
/// assemblies: a third one (<c>//---LIB---</c> splits it off), the library, and the caller (<c>//---CONSUMER---</c>),
/// which is analysed against the library as a metadata and as a source reference.
/// </summary>
public class UncheckedCodeReviewTests
{
    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    /// <summary>The library's and the caller's diagnostics, for the caller built against the library in <paramref name="setup"/>.</summary>
    private static async Task<(ImmutableArray<Diagnostic> Library, ImmutableArray<Diagnostic> Caller, string CallerSource)> Run(string program, string setup)
    {
        var split = program.IndexOf("//---CONSUMER---", StringComparison.Ordinal);
        var library = program.Substring(0, split);
        var caller = program.Substring(split);
        var extra = new List<MetadataReference>();
        var third = library.IndexOf("//---LIB---", StringComparison.Ordinal);
        if (third >= 0)
        {
            extra.Add(AnalyzerTestHarness.CompileLibraryReference(library.Substring(0, third), "ReviewThird", buildProperties: null, generators: null));
            library = library.Substring(third);
        }

        var libraryDiags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(library, extra, buildProperties: null, extraGenerators: null, Analyzers()).ConfigureAwait(false);
        var reference = string.Equals(setup, "source", StringComparison.Ordinal)
            ? AnalyzerTestHarness.LibraryCompilation(library, "ReviewLib", buildProperties: null, generators: null, extra).ToMetadataReference()
            : AnalyzerTestHarness.CompileLibraryReference(library, "ReviewLib", buildProperties: null, generators: null, configure: null, extra);
        var callerDiags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(caller, extra.Append(reference).ToArray(), buildProperties: null, extraGenerators: null, Analyzers()).ConfigureAwait(false);
        return (libraryDiags, callerDiags, caller);
    }

    /// <summary>Each of <paramref name="methods"/> (of <c>App</c>) has an error, named or on its line.</summary>
    private static void AssertNotProved(ImmutableArray<Diagnostic> diags, string source, params string[] methods)
    {
        var lines = source.Split('\n');
        foreach (var method in methods)
        {
            var line = Array.FindIndex(lines, l => l.Contains($" {method}(", StringComparison.Ordinal) && l.Contains("public static", StringComparison.Ordinal));
            Assert.True(line >= 0, $"no method {method}");
            Assert.True(
                diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) &&
                               (d.GetMessage(CultureInfo.InvariantCulture).Contains($"App.{method}", StringComparison.Ordinal) || d.Location.GetLineSpan().StartLinePosition.Line == line)),
                $"App.{method} was not refused:\n{Show(diags)}");
        }
    }

    private static void AssertProved(ImmutableArray<Diagnostic> diags, string source, params string[] methods)
    {
        var lines = source.Split('\n');
        foreach (var method in methods)
        {
            var line = Array.FindIndex(lines, l => l.Contains($" {method}(", StringComparison.Ordinal) && l.Contains("public static", StringComparison.Ordinal));
            Assert.False(
                diags.Any(d => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal) &&
                               (d.GetMessage(CultureInfo.InvariantCulture).Contains($"App.{method}", StringComparison.Ordinal) || d.Location.GetLineSpan().StartLinePosition.Line == line)),
                $"App.{method} was refused:\n{Show(diags)}");
        }
    }

    public static TheoryData<string> Setups => ["metadata", "source"];

    // ---- 1. A constructor runs its base constructor ---------------------------------------------------------------

    /// <summary>b01, b13: D's constructor (implicit, or written and empty) runs Base(), which throws; D's record said checked.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Constructor_WhoseBaseConstructorIsNotChecked_IsNotTrusted(string setup)
    {
        foreach (var ctor in new[] { "", "public D() { }" })
        {
            var (_, caller, source) = await Run($$"""
                using System;
                using Verifiable.Contracts;
                namespace L;
                public abstract record Base { protected Base() { throw new InvalidOperationException("base ctor"); } }
                [Verifiable] public sealed record D : Base { {{ctor}} public int Seven() => 7; }
                [Verifiable] public abstract record Good { protected Good() { } }
                [Verifiable] public sealed record E : Good { public int Seven() => 7; }
                //---CONSUMER---
                using Verifiable.Contracts;
                using L;
                [Verifiable] public static class App
                {
                    public static int Seven() { Spec.Ensures<int>(r => r == 7, "Wrong: Base() throws."); return new D().Seven(); }
                    public static int GoodSeven() { Spec.Ensures<int>(r => r == 7, "Good() is checked."); return new E().Seven(); }
                }
                """, setup);
            AssertNotProved(caller, source, "Seven");
            AssertProved(caller, source, "GoodSeven");
        }
    }

    /// <summary>b18: constructing D runs the static constructor of its base type, which throws.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task Construction_RunsTheBaseTypesStaticConstructor(string setup)
    {
        var (_, caller, source) = await Run("""
            using System;
            using Verifiable.Contracts;
            namespace L;
            public abstract record Base { static Base() { throw new InvalidOperationException("base cctor"); } }
            [Verifiable] public sealed record D(int X) : Base;
            //---CONSUMER---
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int One() { Spec.Ensures<int>(r => r == 1, "Wrong: Base's static constructor throws."); var d = new D(1); return 1; }
            }
            """, setup);
        AssertNotProved(caller, source, "One");
    }

    // ---- 3. [MapTo] -----------------------------------------------------------------------------------------------

    /// <summary>h01, h02, h03: a projection runs a constructor, getters and setters, which may be code nobody checked.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task MapTo_ThatRunsUncheckedMembers_IsNotTrusted(string setup)
    {
        var (_, caller, source) = await Run("""
            using System;
            using Verifiable.Contracts;
            namespace L;
            public sealed record Out { public int A { get; init; } public Out() { throw new InvalidOperationException("Out()"); } }
            public sealed record Ext(int A) { public int A { get => throw new InvalidOperationException("A.get"); init { } } }
            [Verifiable] public sealed record Out2(int A);
            [Verifiable] public sealed record In(int A);
            [Verifiable, MapTo(typeof(Out2))] public sealed record In3(int B) { public int A { [Unverifiable] get => throw new InvalidOperationException("A.get"); } }
            [Verifiable] public static partial class Mapper
            {
                [MapTo] public static partial Out ToOut(In x);
                [MapTo] public static partial Out2 FromExt(Ext x);
                [MapTo] public static partial Out2 Good(In x);
            }
            //---CONSUMER---
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int H1(In i) { Spec.Requires(i is not null, "i"); Spec.Ensures<int>(r => r == 1, "Wrong: Out() throws."); var o = Mapper.ToOut(i); return 1; }
                public static int H2(Ext e) { Spec.Requires(e is not null, "e"); Spec.Ensures<int>(r => r == 1, "Wrong: Ext.A throws."); var o = Mapper.FromExt(e); return 1; }
                public static int H3(In3 i) { Spec.Requires(i is not null, "i"); Spec.Ensures<int>(r => r == 1, "Wrong: In3.A throws."); var o = i.ToOut2(); return 1; }
                public static int Fine(In i) { Spec.Requires(i is not null, "i"); Spec.Ensures<int>(r => r == 1, "Everything it runs is checked."); var o = Mapper.Good(i); return 1; }
            }
            """, setup);
        AssertNotProved(caller, source, "H1", "H2", "H3");
        AssertProved(caller, source, "Fine");
    }

    // ---- 4. Exemptions by markers anyone can write ----------------------------------------------------------------

    /// <summary>g01, d01, d02: a hand-written <c>[CompilerGenerated]</c> getter, setter or struct constructor is user code.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task HandWrittenCompilerGenerated_IsNotTrusted(string setup)
    {
        var (_, caller, source) = await Run("""
            using System;
            using System.Runtime.CompilerServices;
            using Verifiable.Contracts;
            namespace L;
            public sealed class Box
            {
                public string? S { get; init; }
                public string Pick { [CompilerGenerated] get => S ?? null!; }
                public int Boom { [CompilerGenerated] get => throw new InvalidOperationException("Boom"); }
            }
            public struct S { public int V; [CompilerGenerated] public S() { V = 1; throw new InvalidOperationException("S()"); } }
            [Verifiable] public sealed record P(int A)
            {
                public int X { [Unverifiable, CompilerGenerated] get => throw new InvalidOperationException(); }
            }
            //---CONSUMER---
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static bool NotNull(Box b) { Spec.Requires(b is not null, "b"); Spec.Ensures<bool>(r => r, "Wrong: Pick is null."); return b.Pick is not null; }
                public static int Boom(Box b) { Spec.Requires(b is not null, "b"); Spec.Ensures<int>(r => r == 1, "Wrong: Boom throws."); var k = b.Boom; return 1; }
                public static int Ctor() { Spec.Ensures<int>(r => r == 1, "Wrong: S() throws."); var s = new S(); return 1; }
                public static int X(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: X throws."); var k = p.X; return 1; }
                public static int A(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == p.A, "A is the compiler's."); return p.A; }
            }
            """, setup);
        AssertNotProved(caller, source, "NotNull", "Boom", "Ctor", "X");
        AssertProved(caller, source, "A");
    }

    /// <summary>k02: a type in a namespace named like .NET's or Verifiable.Contracts' is user code (decided by assembly).</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task NamespaceNames_DoNotExempt(string setup)
    {
        var (_, caller, source) = await Run("""
            using System;
            using Verifiable.Contracts;
            namespace Verifiable.Contracts.Extras
            {
                [Verifiable] public sealed record P(int A) { public int X { [Unverifiable] get => throw new InvalidOperationException("X"); } }
            }
            namespace System.Extras
            {
                [Verifiable] public sealed record Q(int A) { public int X { [Unverifiable] get => throw new InvalidOperationException("X"); } }
            }
            //---CONSUMER---
            using Verifiable.Contracts;
            using Verifiable.Contracts.Extras;
            using System.Extras;
            [Verifiable] public static class App
            {
                public static int A(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: X throws."); var k = p.X; return 1; }
                public static int B(Q q) { Spec.Requires(q is not null, "q"); Spec.Ensures<int>(r => r == 1, "Wrong: X throws."); var k = q.X; return 1; }
            }
            """, setup);
        AssertNotProved(caller, source, "A", "B");
    }

    /// <summary>r01: a member written in a <c>[Refined&lt;T&gt;]</c> type's own part is not the generator's; its generated members are trusted.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task RefinedType_OwnMembers_AreNotExempt(string setup)
    {
        var (_, caller, source) = await Run("""
            using System;
            using Verifiable.Contracts;
            namespace L;
            [Refined<int>("positive")]
            public readonly partial record struct Pos
            {
                public static bool IsValid(int v) => v > 0;
                public int Twice { [Unverifiable] get => throw new InvalidOperationException("Twice"); }
            }
            //---CONSUMER---
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int One(Pos p) { Spec.Ensures<int>(r => r == 1, "Wrong: Twice throws."); var k = p.Twice; return 1; }
                public static int Value(Pos p) { Spec.Ensures<int>(r => r > 0, "Generated, and the type's rule."); return p.Value; }
            }
            """, setup);
        AssertNotProved(caller, source, "One");
        AssertProved(caller, source, "Value");
    }

    /// <summary>s05, d05: the same in one compilation.</summary>
    [Fact]
    public async Task RefinedType_OwnUnverifiableMember_IsNotTrustedInTheSameCompilation()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            namespace L;
            [Refined<int>("positive")]
            public readonly partial record struct Pos
            {
                public static bool IsValid(int v) => v > 0;
                public int Twice { [Unverifiable] get => throw new InvalidOperationException("Twice"); }
            }
            [Verifiable] public sealed record P(int A) { public int X { [Unverifiable] get => throw new InvalidOperationException("X"); } }
            [Verifiable] public static class App
            {
                public static int One(Pos p) { Spec.Ensures<int>(r => r == 1, "Wrong: Twice throws."); var k = p.Twice; return 1; }
                public static int X(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: X throws."); var k = p.X; return 1; }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());
        AssertNotProved(diags, source, "One", "X");
    }

    // ---- 6. Members the compiler writes that call user code ------------------------------------------------------

    /// <summary>t01, t02, e03: a record's ToString and GetHashCode run getters and the members' own ToString and GetHashCode.</summary>
    [Theory]
    [MemberData(nameof(Setups))]
    public async Task CompilerWrittenMembers_ThatCallUncheckedCode_AreNotTrusted(string setup)
    {
        var (_, caller, source) = await Run("""
            using System;
            namespace T;
            public sealed record Q(int V) { public override string ToString() => throw new InvalidOperationException("Q.ToString"); }
            public sealed record H(int V) { public override int GetHashCode() => throw new InvalidOperationException("H.GetHashCode"); }
            //---LIB---
            using System;
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record P(int A) { public int X { [Unverifiable] get => throw new InvalidOperationException("X.get"); } }
            [Verifiable] public sealed record PQ(T.Q Q);
            [Verifiable] public sealed record PH(T.H H);
            [Verifiable] public sealed record Fine(int A, string Name);
            //---CONSUMER---
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int T1(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: ToString reads X."); var s = p.ToString(); return 1; }
                public static int T2(PQ p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: ToString calls Q.ToString."); var s = p.ToString(); return 1; }
                public static int E3(PH p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: GetHashCode calls H.GetHashCode."); var s = p.GetHashCode(); return 1; }
                public static int Ok(Fine f) { Spec.Requires(f is not null, "f"); Spec.Ensures<int>(r => r == 1, "Only checked code runs."); var s = f.GetHashCode(); return 1; }
            }
            """, setup);
        AssertNotProved(caller, source, "T1", "T2", "E3");
        AssertProved(caller, source, "Ok");
    }

    /// <summary>s02: the same in one compilation.</summary>
    [Fact]
    public async Task CompilerWrittenMembers_ThatCallUncheckedCode_AreNotTrustedInTheSameCompilation()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            namespace L;
            public sealed record Q(int V) { public override string ToString() => throw new InvalidOperationException("Q.ToString"); }
            public sealed record H(int V) { public override int GetHashCode() => throw new InvalidOperationException("H.GetHashCode"); }
            [Verifiable] public sealed record P(Q Q);
            [Verifiable] public sealed record PH(H H);
            [Verifiable] public static class App
            {
                public static int One(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: ToString calls Q.ToString."); var s = p.ToString(); return 1; }
                public static int Two(PH p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: GetHashCode calls H.GetHashCode."); var s = p.GetHashCode(); return 1; }
                public static int Three(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Q's GetHashCode is the compiler's."); var s = p.GetHashCode(); return 1; }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());
        AssertNotProved(diags, source, "One", "Two");
        AssertProved(diags, source, "Three");
    }

    /// <summary>
    /// A constructor of code nobody checked is one verified code may run only where it does nothing but store its
    /// arguments. Each "wrong" type runs more than that, and is refused where it is constructed.
    /// </summary>
    [Theory]
    [InlineData("new D(7)",
        "public sealed record D(int X) { public int Y { get; } = Boom.Int(); }",
        "public sealed record D(int X) { public int Y { get; init; } }")]
    [InlineData("new D(7)",
        "public class B { public B(int v) { } } public sealed class D(int x) : B(Boom.Int()) { public int X => x; }",
        "public class B { public B(int v) { } } public sealed class D(int x) : B(x) { public int X => x; }")]
    [InlineData("new D(7)",
        "public class B { public B() { Boom.Int(); } } public sealed class D : B { public int X { get; } public D(int x) { X = x; } }",
        "public sealed class D { public int X { get; } public D(int x) { X = x; } }")]
    [InlineData("new D((7, 7))",
        "public sealed class D { public readonly (Money, int) P; public D((int, int) t) { P = t; } }",
        "public sealed class D { public readonly (long, int) P; public D((int, int) t) { P = t; } }")]
    public async Task ConstructorsThatDoMoreThanStore_AreRefused(string creation, string wrong, string right)
    {
        const string Shared = """
            using System;
            using Verifiable.Contracts;
            namespace L;
            public static class Boom { public static int Int() => throw new InvalidOperationException("boom"); }
            public readonly record struct Money(int V) { public static implicit operator Money(int v) => new Money(Boom.Int()); }
            [Verifiable] public static class App { public static object Make() => CREATION; }
            """;

        foreach (var (declaration, refused) in new[] { (wrong, true), (right, false) })
        {
            var source = Shared.Replace("CREATION", creation, StringComparison.Ordinal) + "\n" + declaration;
            var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer());
            // The sixth line makes the D.
            Assert.True(refused == diags.Any(d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && d.Location.GetLineSpan().StartLinePosition.Line == 5), Show(diags));
        }
    }

    // ---- 7. Virtual property reads --------------------------------------------------------------------------------

    /// <summary>v01: a property a derived type may override, read on an unsealed type, runs the override.</summary>
    [Fact]
    public async Task VirtualPropertyRead_OnAnUnsealedType_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public record P(int A)
            {
                public virtual int X { get; init; }
                public virtual int Y => 1;
            }
            [Verifiable] public sealed record S(int A) : P(A);
            [Verifiable] public static class App
            {
                public static int A(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: an override of X may throw."); var k = p.X; return 1; }
                public static int B(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == 1, "Wrong: an override of Y may throw."); var k = p.Y; return 1; }
                public static int Sealed(S s) { Spec.Requires(s is not null, "s"); Spec.Ensures<int>(r => r == 1, "S is sealed."); return s.Y; }
                public static int Plain(P p) { Spec.Requires(p is not null, "p"); Spec.Ensures<int>(r => r == p.A, "A is not virtual."); return p.A; }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());
        AssertNotProved(diags, source, "A", "B");
        AssertProved(diags, source, "Sealed", "Plain");
    }

    // ---- 8. Non-null returns --------------------------------------------------------------------------------------

    /// <summary>z01, s03: a method whose return type is not nullable must not return null (every caller assumes it).</summary>
    [Fact]
    public async Task NonNullableReturn_ThatMayBeNull_IsAnError()
    {
        const string source = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public sealed record Square(int Size);
            [Verifiable] public static class Lib
            {
                public static Square Pick(int s) => s > 0 ? new Square(s) : null!;
            #pragma warning disable CS8603 // the warning a build may ignore
                public static Square Pick3(int s) { Square? q = null; if (s > 0) q = new Square(s); return q; }
            #pragma warning restore CS8603
                public static bool TryPick(int s, out Square q) { q = null!; return s > 0; }
                public static Square Fine(int s) => new Square(s);
                public static Square? Maybe(int s) => s > 0 ? new Square(s) : null;
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());
        foreach (var name in new[] { "Lib.Pick", "Lib.Pick3", "Lib.TryPick" })
        {
            Assert.True(diags.Any(d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(name + " ", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("not nullable", StringComparison.Ordinal)), $"{name}:\n{Show(diags)}");
        }
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && (d.GetMessage(CultureInfo.InvariantCulture).Contains("Lib.Fine ", StringComparison.Ordinal) || d.GetMessage(CultureInfo.InvariantCulture).Contains("Lib.Maybe ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The same for a collection, whose null has no case of its own in the model: a caller in another assembly proved
    /// <c>Lib.List(0).Count &gt;= 0</c>, which throws. The goal is set where the code can give null (a <c>!</c>, a
    /// <c>null</c> or <c>default</c> value, a value C# says may be null); the common ways to avoid null still prove.
    /// </summary>
    [Fact]
    public async Task NonNullableCollectionReturn_ThatMayBeNull_IsAnError()
    {
        const string source = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace L;
            [Verifiable] public static class Lib
            {
                public static ImmutableList<int> List(int s) => s > 0 ? ImmutableList<int>.Empty : null!;
                public static ImmutableList<int> Default(int s) => s > 0 ? ImmutableList<int>.Empty : default!;
            #pragma warning disable CS8603 // the warning a build may ignore
                public static ImmutableList<int> Local(int s) { ImmutableList<int>? q = null; if (s > 0) q = ImmutableList<int>.Empty; return q; }
            #pragma warning restore CS8603
                public static bool TryList(int s, out ImmutableList<int> q) { q = null!; return s > 0; }
                public static ImmutableList<int> Same(ImmutableList<int> p) => p;
                public static ImmutableList<int> Tested(ImmutableList<int>? p) => p is null ? ImmutableList<int>.Empty : p;
                public static ImmutableList<int> Added(ImmutableList<int> p) => p.Add(1);
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, Analyzers());
        foreach (var name in new[] { "Lib.List", "Lib.Default", "Lib.Local", "Lib.TryList" })
        {
            Assert.True(diags.Any(d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(name + " ", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains("not nullable", StringComparison.Ordinal)), $"{name}:\n{Show(diags)}");
        }

        foreach (var name in new[] { "Lib.Same", "Lib.Tested", "Lib.Added" })
        {
            Assert.False(diags.Any(d => d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains(name + " ", StringComparison.Ordinal)), $"{name}:\n{Show(diags)}");
        }
    }

    // ---- Gatekeeper ------------------------------------------------------------------------------------------------

    /// <summary>A callee in a referenced project's source: its location is in another compilation, so it is not shown (it was AD0001).</summary>
    [Fact]
    public async Task UnverifiedCalleeInAProjectReference_IsReportedWithoutAnAnalyzerCrash()
    {
        var (_, caller, _) = await Run("""
            namespace L;
            public static class Plain { public static int Seven() => 7; }
            //---CONSUMER---
            using Verifiable.Contracts;
            using L;
            [Verifiable] public static class App
            {
                public static int Seven() { Spec.Ensures<int>(r => r == 7, "x"); return Plain.Seven(); }
            }
            """, "source");
        Assert.Contains(caller, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal));
        Assert.DoesNotContain(caller, d => string.Equals(d.Id, "AD0001", StringComparison.Ordinal));
    }
}
