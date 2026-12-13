using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #315, #316, #317: calls the program makes that are not written as a call (the <c>Dispose()</c> of a <c>using</c>, the
/// <c>ToString()</c> of a string concatenation, the <c>init</c>/<c>set</c> accessor of an initializer, a constructor, the
/// override a call through a base type runs, the members a <c>foreach</c> calls, a type's static initialization). Each one
/// gets every check an explicit call gets: the callee must be checked code, its <c>Spec.Requires</c> hold at the site, its
/// receiver keeps its type's rules, and a cycle through it needs <c>Spec.Decreases</c>. Every "Wrong" program here throws
/// or never returns at run time (the witnesses are in <c>Soundness/Corpus/hiddencalls</c>).
/// </summary>
public class HiddenCallTests
{
    private static Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[] Analyzers() => [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()];

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, references, buildProperties: null, extraGenerators: null, Analyzers());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsError(Diagnostic d) =>
        d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal);

    /// <summary>The method <paramref name="method"/> (a line of it) has an error.</summary>
    private static void AssertRefused(ImmutableArray<Diagnostic> diags, string source, string method)
    {
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains(method, StringComparison.Ordinal));
        Assert.True(line >= 0, $"no line declares {method}");
        Assert.True(diags.Any(d => IsError(d) && d.Location.GetLineSpan().StartLinePosition.Line >= line),
            $"{method} was not refused:\n{Show(diags)}");
    }

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.False(diags.Any(d => IsError(d) || d.Severity == DiagnosticSeverity.Warning && d.Id.StartsWith("VER", StringComparison.Ordinal)), Show(diags));

    // ---- #315: constructors and Dispose that were not checked ----

    [Fact]
    public async Task UnverifiedConstructor_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            [Unverifiable]
            public sealed record Sneaky
            {
                public int X { get; }
                public Sneaky(int x) { Spec.Ensures<Sneaky>(s => s.X > 0, "never proved"); X = x; }
            }
            [Verifiable]
            public static class Caller
            {
                public static int Boom(int x)
                {
                    Spec.Ensures<int>(r => r > 0, "Wrong: the constructor's postcondition was never proved.");
                    return new Sneaky(x).X;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && IsError(d));
        AssertRefused(diags, source, "Boom");
    }

    [Fact]
    public async Task UnannotatedConstructor_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            public sealed record Plain
            {
                public int X { get; }
                public Plain(int x) { X = 100 / x; }
            }
            [Verifiable]
            public static class Caller
            {
                public static int Boom(int x)
                {
                    Spec.Ensures<int>(r => true, "Wrong: the constructor divides by zero.");
                    return new Plain(x).X;
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "Boom");
    }

    [Fact]
    public async Task ConstructorsThatOnlyStoreTheirArguments_ProveWithoutBeingVerifiable()
    {
        // A boundary DTO need not be [Verifiable] when its constructor runs nothing anyone wrote but stores: a primary
        // constructor (also one passing its parameters on to the base record), or a body of plain stores.
        const string source = """
            using Verifiable.Contracts;
            public sealed class Pair
            {
                public int A { get; }
                public long B;
                public Pair(int a, int b) { A = a; this.B = b; }
            }
            public record Shape(int Sides);
            public sealed record Square(int Sides, int Size) : Shape(Sides);
            [Verifiable]
            public static class Caller
            {
                public static int First(int a, int b)
                {
                    Spec.Ensures<int>(r => r == a, "A holds the first argument.");
                    return new Pair(a, b).A;
                }

                public static int Sides(int s, int z)
                {
                    Spec.Ensures<int>(r => r == s, "Sides holds the first argument.");
                    return new Square(s, z) is (var sides, _) ? sides : 0;
                }
            }
            """;
        AssertProved(await Analyze(source));
    }

    [Fact]
    public async Task VerifiedConstructorCallingUnverifiedHelper_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            [Unverifiable]
            public static class UncheckedHelper
            {
                public static int Bomb(int x) { Spec.Ensures<int>(r => r > 0, "never proved"); return x; }
            }
            [Unverifiable]
            public sealed record Sneaky
            {
                public int X { get; }
                public Sneaky(int x) { X = UncheckedHelper.Bomb(x); }
            }
            [Verifiable]
            public static class Caller
            {
                public static int Boom(int x)
                {
                    Spec.Ensures<int>(r => r > 0, "Wrong: Bomb's postcondition was never proved.");
                    return new Sneaky(x).X;
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "Boom");
    }

    [Fact]
    public async Task CandidateDispose_InUsing_IsRefused()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public readonly struct BadResource : IDisposable
            {
                [VerifiableCandidate]
                public void Dispose() { int z = 0; _ = 1 / z; }
            }
            [Verifiable]
            public static class Demo
            {
                public static int Run()
                {
                    Spec.Ensures<int>(r => r == 0, "Wrong: Dispose divides by zero.");
                    using var r = new BadResource();
                    return 0;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && IsError(d));
        AssertRefused(diags, source, "Run");
    }

    [Fact]
    public async Task VerifiedConstructorAndDispose_Prove()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Box
            {
                public int X { get; }
                public Box(int x) { Spec.Requires(x > 0, "positive"); Spec.Ensures<Box>(b => b.X == x, "kept"); X = x; }
            }
            [Verifiable]
            public readonly struct Resource : IDisposable
            {
                public void Dispose() { }
            }
            [Verifiable]
            public static class Demo
            {
                public static int Run(int x)
                {
                    Spec.Requires(x > 0, "positive");
                    Spec.Ensures<int>(r => r == x, "The box keeps x.");
                    using var r = new Resource();
                    return new Box(x).X;
                }
            }
            """;
        AssertProved(await Analyze(source));
    }

    // ---- #316: the ToString of a string concatenation ----

    private const string Guarded = """
        using Verifiable.Contracts;
        [Verifiable]
        public readonly record struct Guarded(int X)
        {
            public override string ToString()
            {
                Spec.Requires(X > 0, "X must be positive");
                var q = 100 / X;
                return q > 0 ? "ok" : "no";
            }
        }
        """;

    [Fact]
    public async Task ConcatenationToString_ChecksItsPrecondition()
    {
        const string source = Guarded + """
            [Verifiable]
            public static class Demo
            {
                public static string Boom(int x)
                {
                    Spec.Ensures<string>(r => r is not null, "Wrong: ToString divides by zero for 0.");
                    return "" + new Guarded(x);
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "Boom");
    }

    [Fact]
    public async Task CompoundConcatenationToString_ChecksItsPrecondition()
    {
        const string source = Guarded + """
            [Verifiable]
            public static class Demo
            {
                public static string Boom(int x)
                {
                    Spec.Ensures<string>(r => r is not null, "Wrong: ToString divides by zero for 0.");
                    var s = "a";
                    s += new Guarded(x);
                    return s;
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "Boom");
    }

    [Fact]
    public async Task ConcatenationToString_WithItsPreconditionMet_Proves()
    {
        const string source = Guarded + """
            [Verifiable]
            public static class Demo
            {
                public static string Fine(int x)
                {
                    Spec.Requires(x > 0, "positive");
                    Spec.Ensures<string>(r => r is not null, "A concatenation is never null.");
                    return "" + new Guarded(x);
                }
            }
            """;
        AssertProved(await Analyze(source));
    }

    [Fact]
    public async Task ConcatenationToString_ChecksTheReceiversInvariant()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Bad(int X)
            {
                [Invariant("X is positive.")]
                public bool Positive => X > 0;
                public override string ToString() => (100 / X).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            [Verifiable]
            public static class Demo
            {
                public static string Boom(int x)
                {
                    Spec.Ensures<string>(r => r is not null, "Wrong: ToString divides by zero for 0.");
                    return "" + new Bad(x);
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "Boom");
    }

    [Fact]
    public async Task ConcatenationToString_SelfRecursion_NeedsAMeasure()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Loop(int X)
            {
                public override string ToString() => "" + this;
            }
            [Verifiable]
            public static class Demo
            {
                public static string Boom()
                {
                    Spec.Ensures<string>(r => r is not null, "Wrong: ToString never returns.");
                    return "" + new Loop(1);
                }
            }
            """;
        var diags = await Analyze(source);
        AssertRefused(diags, source, "override string ToString");
    }

    [Fact]
    public async Task ConcatenationToString_MutualRecursion_NeedsAMeasure()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Ping(int X)
            {
                public override string ToString() => "" + new Pong(X);
            }
            [Verifiable]
            public sealed record Pong(int X)
            {
                public override string ToString() => "" + new Ping(X);
            }
            """;
        var diags = await Analyze(source);
        Assert.True(diags.Where(IsError).Skip(1).Any(), Show(diags));
    }

    /// <summary>
    /// A library built without the Verifiable analyzers records nothing as checked, so the <c>ToString()</c> of its types
    /// (a hand-written one, or the one its alias generator wrote) is code nothing here may rely on.
    /// </summary>
    [Fact]
    public async Task ConcatenationToString_OfAnUncheckedAssembly_IsRefused()
    {
        const string library = """
            using Verifiable.Contracts;
            namespace L;
            [Verifiable]
            public readonly record struct Tag(int V)
            {
                public override string ToString() => V == 0 ? throw new System.InvalidOperationException("unchecked") : "tag";
            }
            [TypeAlias<int>("Small.")]
            public readonly partial record struct Qty
            {
                public static bool IsValid(int value) => value >= 1 && value <= 1000;
            }
            """;
        const string app = """
            using Verifiable.Contracts;
            using L;
            [Verifiable]
            public static class App
            {
                public static string ShowTag(Tag t)
                {
                    Spec.Ensures<string>(r => r is not null, "Wrong: ToString throws for 0.");
                    return "" + t;
                }
                public static string ShowQty(Qty q)
                {
                    Spec.Ensures<string>(r => r is not null, "Its ToString was not checked.");
                    return "" + q;
                }
            }
            """;
        var reference = AnalyzerTestHarness.CompileLibraryReference(library, "UncheckedFormatLib", AnalyzerTestHarness.CheckedBuild,
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null));
        var diags = await Analyze(app, reference);
        AssertRefused(diags, app, "ShowTag(Tag t)");
        Assert.True(diags.Where(d => IsError(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains("UncheckedFormatLib", StringComparison.Ordinal)).Skip(1).Any(), Show(diags));
    }

    // ---- #317: cycles through calls that are not written ----

    [Fact]
    public async Task DisposeMutualRecursion_NeedsAMeasure()
    {
        const string source = """
            using System;
            using Verifiable.Contracts;
            [Verifiable]
            public readonly struct A : IDisposable
            {
                public void Dispose() { using var b = new B(); }
            }
            [Verifiable]
            public readonly struct B : IDisposable
            {
                public void Dispose() { using var a = new A(); }
            }
            [Verifiable]
            public static class Demo
            {
                public static int NeverReturns()
                {
                    Spec.Ensures<int>(r => r == 42, "Wrong: A.Dispose never returns.");
                    using var a = new A();
                    return 42;
                }
            }
            """;
        var diags = await Analyze(source);
        AssertRefused(diags, source, "public readonly struct A");
    }

    [Fact]
    public async Task CallThroughAnInterface_CycleNeedsAMeasure()
    {
        const string source = """
            using Verifiable.Contracts;
            public interface IM
            {
                int M();
            }
            [Verifiable]
            public readonly struct S : IM
            {
                public int M() => Demo.Go();
            }
            [Verifiable]
            public static class Demo
            {
                public static int Go()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: Go and M call each other forever.");
                    return ((IM)new S()).M();
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => IsError(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Spec.Decreases", StringComparison.Ordinal));
        AssertRefused(diags, source, "public static int Go()");
    }

    [Fact]
    public async Task CallThroughABaseRecord_CycleNeedsAMeasure()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public abstract record Base
            {
                public abstract int M();
            }
            [Verifiable]
            public sealed record Derived : Base
            {
                public override int M() => Demo.Go();
            }
            [Verifiable]
            public static class Demo
            {
                public static int Go()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: Go and M call each other forever.");
                    return ((Base)new Derived()).M();
                }
            }
            """;
        var diags = await Analyze(source);
        AssertRefused(diags, source, "public sealed record Derived");
    }

    [Fact]
    public async Task UnverifiedOverrideThroughAnInterface_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            public interface IM
            {
                int M();
            }
            [Verifiable]
            public readonly struct S : IM
            {
                [Unverifiable]
                public int M() { int z = 0; return 1 / z; }
            }
            [Verifiable]
            public static class Demo
            {
                public static int Go()
                {
                    Spec.Ensures<int>(r => true, "Wrong: M divides by zero.");
                    return ((IM)new S()).M();
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => IsError(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains("S.M()", StringComparison.Ordinal));
        AssertRefused(diags, source, "public static int Go()");
    }

    [Fact]
    public async Task HandWrittenInitAccessorOfUnverifiedType_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            public sealed record Holder
            {
                private readonly int _x;
                public int X { get => _x; init => _x = 100 / value; }
            }
            [Verifiable]
            public static class Demo
            {
                public static int Make(int x)
                {
                    Spec.Ensures<int>(r => true, "Wrong: the init accessor divides by zero.");
                    return new Holder { X = x }.X;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && IsError(d));
        AssertRefused(diags, source, "Make(int x)");
    }

    [Fact]
    public async Task VerifiedInitAccessorsAndWith_Prove()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Point
            {
                public int X { get; init; }
                public int Y { get; init; }
            }
            [Verifiable]
            public static class Demo
            {
                public static int Make(int x, int y)
                {
                    Spec.Ensures<int>(r => r == y, "The copy keeps Y.");
                    var p = new Point { X = x, Y = y };
                    return (p with { X = 0 }).Y;
                }
            }
            """;
        AssertProved(await Analyze(source));
    }

    // ---- other calls the compiler adds ----

    [Fact]
    public async Task ForeachOverUnverifiedEnumerator_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            public sealed class Bag
            {
                public Walker GetEnumerator() => new Walker();
            }
            public sealed class Walker
            {
                public int Current => 1;
                public bool MoveNext() => throw new System.InvalidOperationException("unchecked");
            }
            [Verifiable]
            public static class Demo
            {
                public static int Count(Bag bag)
                {
                    Spec.Requires(bag is not null, "a bag");
                    Spec.Ensures<int>(r => r >= 0, "Wrong: MoveNext throws.");
                    var n = 0;
                    foreach (var x in bag)
                    {
                        Spec.LoopInvariant(n >= 0, "counting");
                        n = 0;
                    }
                    return n;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && IsError(d));
        AssertRefused(diags, source, "Count(Bag bag)");
    }

    [Fact]
    public async Task StaticInitializationOfUnverifiedType_BeforeAVerifiedStaticMethod_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            public static class Holder
            {
                private static readonly int Zero = Unchecked.Zero();
                [Verifiable]
                public static int One() { Spec.Ensures<int>(r => r == 1, "one"); return 1; }
            }
            public static class Unchecked
            {
                public static int Zero() => throw new System.InvalidOperationException("unchecked");
            }
            [Verifiable]
            public static class Demo
            {
                public static int Go()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: the static initialization of Holder throws.");
                    return Holder.One();
                }
            }
            """;
        var diags = await Analyze(source);
        AssertRefused(diags, source, "public static int Go()");

        // One itself throws when it is the first use of Holder, from anywhere: it is not proved either.
        Assert.Contains(diags, d => IsError(d) && d.GetMessage(CultureInfo.InvariantCulture).Contains("Holder.One", StringComparison.Ordinal) &&
                                    d.GetMessage(CultureInfo.InvariantCulture).Contains("static initialization", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InterpolationOfAUserType_IsRefused()
    {
        const string source = Guarded + """
            [Verifiable]
            public static class Demo
            {
                public static string Boom(int x)
                {
                    Spec.Ensures<string>(r => r is not null, "Wrong: ToString divides by zero for 0.");
                    return $"value {new Guarded(x)}";
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "Boom");
    }

    [Fact]
    public async Task InitAccessorRecursion_NeedsAMeasure()
    {
        const string source = """
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Box
            {
                private readonly int _v;
                public int V { get => _v; init => _v = Demo.Make(value).V; }
            }
            [Verifiable]
            public static class Demo
            {
                public static Box Make(int x)
                {
                    Spec.Ensures<Box>(r => r.V == 0 || r.V != 0, "Wrong: Make never returns.");
                    return new Box { V = x };
                }
            }
            """;
        var diags = await Analyze(source);
        // The init accessor is refused for its own reasons too (it stores a field, and the prover does not follow an
        // accessor that is not an auto one); the cycle through it must be found on its own.
        Assert.True(diags.Any(d => string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("Spec.Decreases", StringComparison.Ordinal)), Show(diags));
    }

    // ---- #330: collection expressions and static initializers ----

    [Fact]
    public async Task CollectionExpression_UnverifiedBuilder_IsRefused()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            using Verifiable.Contracts;
            [CollectionBuilder(typeof(BagBuilder), nameof(BagBuilder.Create))]
            public readonly struct Bag : IEnumerable<int>
            {
                public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException();
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public static class BagBuilder { public static Bag Create(ReadOnlySpan<int> items) { var z = items.Length; _ = 1 / z; return default; } }
            [Verifiable]
            public static class Demo
            {
                public static int Make()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: the builder divides by zero.");
                    Bag b = [];
                    return 1;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && IsError(d));
        AssertRefused(diags, source, "Make()");
    }

    [Fact]
    public async Task CollectionExpression_UnverifiedConstructor_IsRefused()
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using Verifiable.Contracts;
            public sealed class Bag : IEnumerable<int>
            {
                public Bag() { var z = 0; _ = 1 / z; }
                public void Add(int x) { }
                public IEnumerator<int> GetEnumerator() => throw new InvalidOperationException();
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            [Verifiable]
            public static class Demo
            {
                public static int Make()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: the constructor divides by zero.");
                    Bag b = [];
                    return 1;
                }
            }
            """;
        var diags = await Analyze(source);
        Assert.Contains(diags, d => string.Equals(d.Id, "VER006", StringComparison.Ordinal) && IsError(d));
        AssertRefused(diags, source, "Make()");
    }

    [Fact]
    public async Task StaticInitializer_CallingVerifiedCodeAgainstItsPrecondition_IsRefused()
    {
        const string source = """
            using Verifiable.Contracts;
            public static class Holder { public static readonly int X = H.Div(0); }
            [Verifiable] public static class H { public static int Div(int d) { Spec.Requires(d != 0, "nz"); return 10 / d; } }
            [Verifiable]
            public static class Demo
            {
                public static int F()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: reading Holder.X divides by zero.");
                    return Holder.X > 0 ? 1 : 1;
                }
            }
            """;
        AssertRefused(await Analyze(source), source, "F()");
    }

    [Fact]
    public async Task StaticInitializer_CallingVerifiedCodeWithNothingToCheck_Proves()
    {
        const string source = """
            using Verifiable.Contracts;
            public static class Holder { public static readonly int X = H.Clamp(4) + 1; }
            [Verifiable] public static class H { public static int Clamp(int d) { Spec.Ensures<int>(r => r >= 0, "nn"); return d < 0 ? 0 : d; } }
            [Verifiable]
            public static class Demo
            {
                public static int F()
                {
                    Spec.Ensures<int>(r => r == 1, "One.");
                    return Holder.X > 0 ? 1 : 1;
                }
            }
            """;
        AssertProved(await Analyze(source));
    }

    // ---- the shared list of calls ----

    [Fact]
    public async Task ExecutedCalls_NamesEachHiddenCall()
    {
        const string source = """
            using System;
            public sealed class R : IDisposable { public void Dispose() { } public override string ToString() => "r"; public int P { get; set; } }
            public static class C
            {
                public static string M(R r)
                {
                    using (r) { }
                    var t = new R { P = 1 };
                    return "x" + r;
                }
            }
            """;
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("t",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source)],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var tree = compilation.SyntaxTrees[0];
        var model = compilation.GetSemanticModel(tree);
        var method = (await tree.GetRootAsync()).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Single(m => m.Identifier.Text == "M");
        var calls = model.GetOperation(method)!.DescendantsAndSelf().SelectMany(op => ExecutedCalls.Of(op)).ToList();
        Assert.Contains(calls, c => c.Kind == ExecutedCallKind.Dispose && c.Method?.Name == "Dispose");
        Assert.Contains(calls, c => c.Kind == ExecutedCallKind.ToString && c.Method?.Name == "ToString");
        Assert.Contains(calls, c => c.Kind == ExecutedCallKind.Setter && c.Method?.MethodKind == MethodKind.PropertySet);
        Assert.Contains(calls, c => c.Kind == ExecutedCallKind.Construction && c.Method?.MethodKind == MethodKind.Constructor);
    }
}
