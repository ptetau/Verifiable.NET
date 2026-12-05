using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Generic pure code (#203): generic helpers are expanded for the call's type arguments (monomorphized sorts), generic
/// records are modelled per instantiation, a type parameter is never given equality or rules it cannot know, and the
/// contracts of generic members and operators cross assembly boundaries.
/// </summary>
public class GenericCodeTests
{
    private const string Usings = """
        using System;
        using System.Collections.Immutable;
        using System.Numerics;
        using Verifiable.Contracts;
        """;

    private static async Task<Diagnostic[]> Analyze(string types, string body) =>
        (await AnalyzerTestHarness.AnalyzeAsync($$"""
            {{Usings}}
            namespace Sample;
            {{types}}
            [Verifiable]
            public static class X
            {
                {{body}}
            }
            """, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static void AssertProved(Diagnostic[] diags) =>
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error && d.Id != "AD0001"), Show(diags));

    private static void AssertRejected(Diagnostic[] diags, string id, string text) =>
        Assert.True(diags.Any(d => d.Id == id && d.GetMessage().Contains(text)), Show(diags));

    // ----- Helper expansion -------------------------------------------------------------------------------------------

    [Fact]
    public async Task GenericHelpers_AreExpandedForTheirTypeArguments()
    {
        var diags = await Analyze("public readonly record struct Interval<T>(T Lo, T Hi);", """
            public static T Id<T>(T a) => a;
            public static T Id2<T>(T a) => Id(a);
            public static int Len<T>(ImmutableArray<T> xs) { Spec.Requires(!xs.IsDefault); return xs.Length; }
            public static Interval<T> Mk<T>(T a, T b) => new Interval<T>(a, b);
            public static T Def<T>() => default!;

            public static string UseId2(string s) { Spec.Ensures<string>(r => r == s); return Id2(s); }
            public static int UseLen(int x) { Spec.Ensures<int>(r => r == 2); return Len(ImmutableArray.Create(x, x)); }
            public static int UseMk(int x) { Spec.Ensures<int>(r => r == x); return Mk(x, 2).Lo; }
            public static string? UseDef() { Spec.Ensures<string?>(r => r == null); return Def<string>(); }
            public static int UseDefInt() { Spec.Ensures<int>(r => r == 0); return Def<int>(); }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ExpandedGenericHelper_IsNotTrustedBeyondItsBody()
    {
        var diags = await Analyze("public readonly record struct Interval<T>(T Lo, T Hi);", """
            public static Interval<T> Swap<T>(Interval<T> i) => new Interval<T>(i.Hi, i.Lo);
            public static int UseSwap(int a, int b) { Spec.Ensures<int>(r => r == a); return Swap(new Interval<int>(a, b)).Lo; }
            """);
        AssertRejected(diags, "VER102", "Postcondition");
    }

    [Fact]
    public async Task NestedExpressionBodiedHelpers_NameTheirArgumentsOnce()
    {
        // #218: without naming each argument once, H4 inlines 4^4 copies of H1's arguments and runs out of memory.
        var watch = Stopwatch.StartNew();
        var diags = await Analyze("", """
            public static long H1(long a, long b) => (a + b) - (a - b) + a * b;
            public static long H2(long a, long b) => H1(H1(b, a), H1(a, b));
            public static long H3(long a, long b) => H2(H2(b, a), H2(a, b));
            public static long H4(long a, long b) => H3(H3(b, a), H3(a, b));
            [UncheckedArithmetic]
            public static long M(long a, long b) { Spec.Ensures<long>(r => r == H4(a, b)); return H4(a, b); }
            """.Replace("public static long H", "[UncheckedArithmetic] public static long H"));
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER103");
        Assert.DoesNotContain(diags, d => d.Id == "VER102" && d.GetMessage().Contains("X.M"));
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(2), $"took {watch.Elapsed}");
    }

    // ----- Generic records ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task GenericRecords_ConstructCopyCompareAndMatchPerInstantiation()
    {
        var diags = await Analyze("public readonly record struct Interval<T>(T Lo, T Hi); public sealed record Box<T>(T Item, int Size);", """
            public static Interval<int> Shift(Interval<int> i) { Spec.Ensures<Interval<int>>(r => r.Lo == 0 && r.Hi == i.Hi); return i with { Lo = 0 }; }
            public static bool Same(Interval<int> a, Interval<int> b) { Spec.Ensures<bool>(r => r == (a.Lo == b.Lo && a.Hi == b.Hi)); return a == b; }
            public static bool Low(Interval<long> a) { Spec.Ensures<bool>(r => r == (a.Lo == 1)); return a is (1, _); }
            public static string Item(string s) { Spec.Ensures<string>(r => r == s); return new Box<string>(s, 1).Item; }
            public static bool Present(Box<string>? b) { Spec.Ensures<bool>(r => r == (b is not null)); return b != null; }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task PhantomTypeParameter_KeepsTheTypeRules()
    {
        // TUnit is stored nowhere, so a Quantity<TUnit> returned by generic code was checked against its invariant.
        var diags = await Analyze("""
            public interface IUnit { }
            public sealed class Meters : IUnit { }
            [Verifiable]
            public readonly record struct Quantity<TUnit>(decimal Value) where TUnit : IUnit
            {
                [Invariant("Never negative.")] public bool NonNegative => Value >= 0m;
                public static Quantity<TUnit> operator +(Quantity<TUnit> a, Quantity<TUnit> b)
                {
                    Spec.Requires(a.Value <= 1000m && b.Value <= 1000m, "Small.");
                    var sum = a.Value + b.Value;
                    return new Quantity<TUnit>(sum);
                }
                public static Quantity<TUnit> Less(Quantity<TUnit> a) => new Quantity<TUnit>(a.Value - 1m);
            }
            """, """
            public static decimal Add(Quantity<Meters> a, Quantity<Meters> b)
            {
                Spec.Requires(a.Value <= 10m && b.Value <= 10m);
                Spec.Ensures<decimal>(r => r >= 0m);
                return (a + b).Value;
            }
            """);
        Assert.DoesNotContain(diags, d => d.Id == "VER102" && d.GetMessage().Contains("X.Add"));
        AssertRejected(diags, "VER102", "Never negative.");
    }

    [Fact]
    public async Task StoredTypeParameter_DoesNotTakeTheRulesOfTheTypeArgument()
    {
        // Wrap<T> stores a T: default(T) may have made it, so P's rule is not assumed of what the generic code returns.
        var diags = await Analyze("""
            [Verifiable]
            public readonly record struct P(int Value) { [Invariant("Positive.")] public bool Positive => Value > 0; }
            public readonly record struct Wrap<T>(T Item);
            """, """
            public static Wrap<T> Empty<T>() { var w = new Wrap<T>(default!); return w; }
            public static int Use() { Spec.Ensures<int>(r => r > 0); return Empty<P>().Item.Value; }
            """);
        AssertRejected(diags, "VER102", "Postcondition");
    }

    // ----- What a type parameter does not know -------------------------------------------------------------------------

    [Fact]
    public async Task EqualityOnATypeParameter_IsRefused()
    {
        // A T may be a class whose Equals is false for itself: `a == a` is not true for every T.
        var diags = await Analyze("public readonly record struct Interval<T>(T Lo, T Hi);", """
            public static bool Refl<T>(Interval<T> a) { Spec.Ensures<bool>(r => r); return a == a; }
            """);
        AssertRejected(diags, "VER101", "'T' is a type parameter");
    }

    [Fact]
    public async Task ItemEqualityOnATypeParameter_IsRefused()
    {
        var diags = await Analyze("", """
            public static bool Has<T>(ImmutableArray<T> xs, T x) { Spec.Requires(!xs.IsDefault); return xs.Contains(x); }
            """);
        AssertRejected(diags, "VER101", "type parameter 'T'");
    }

    [Fact]
    public async Task NullTestOnATypeParameter_IsRefused()
    {
        var diags = await Analyze("", """
            public static bool IsNull<T>(T a) { Spec.Ensures<bool>(r => !r); return a is null; }
            """);
        AssertRejected(diags, "VER101", "type parameter 'T'");
    }

    [Fact]
    public async Task GenericMath_IsRefused()
    {
        var diags = await Analyze("", """
            public static T Add<T>(T a, T b) where T : INumber<T> => a + b;
            public static int Use(int x) { Spec.Requires(x >= 0 && x < 100); Spec.Ensures<int>(r => r == x + x); return Add(x, x); }
            """);
        Assert.Contains(diags, d => d.Id == "VER006" && d.GetMessage().Contains("op_Addition"));
        AssertRejected(diags, "VER102", "Postcondition");
    }

    // ----- Across assemblies -----------------------------------------------------------------------------------------

    private const string Library = """
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Lib;

        public interface IUnit { }
        public sealed class Meters : IUnit { }

        [Verifiable]
        public readonly record struct Interval<T>(T Lo, T Hi);

        [Verifiable]
        public readonly record struct Quantity<TUnit>(decimal Value) where TUnit : IUnit
        {
            [Invariant("Never negative.")] public bool NonNegative => Value >= 0m;

            public static Quantity<TUnit> operator +(Quantity<TUnit> a, Quantity<TUnit> b)
            {
                Spec.Requires(a.Value <= 1000000m && b.Value <= 1000000m, "Small.");
                Spec.Ensures<Quantity<TUnit>>(r => r.Value == a.Value + b.Value, "The sum.");
                var sum = a.Value + b.Value;
                return new Quantity<TUnit>(sum);
            }
        }

        [Verifiable]
        public sealed record Box<T>(T Item, int Size);

        [Verifiable]
        public static class Api
        {
            public static int Len<T>(ImmutableArray<T> xs)
            {
                Spec.Requires(!xs.IsDefault, "Not default.");
                Spec.Ensures<int>(r => r == xs.Length, "Its length.");
                return xs.Length;
            }

            public static Interval<T> Mk<T>(T a, T b) => new Interval<T>(a, b);

            public static Box<T> Grow<T>(Box<T> b)
            {
                Spec.Requires(b != null && b.Size < 1000, "Small.");
                Spec.Ensures<Box<T>>(r => r != null && r.Size == b.Size + 1, "One more.");
                return b with { Size = b.Size + 1 };
            }
        }
        """;

    private static async Task<Diagnostic[]> AnalyzeWithLibrary(string body) =>
        (await AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            {{Usings}}
            using Lib;
            namespace App;
            [Verifiable]
            public static class Caller
            {
                {{body}}
            }
            """, [AnalyzerTestHarness.CompileLibraryReference(Library, "Lib")], null, null,
            new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    [Fact]
    public async Task GenericLibrary_ExportsItsContracts_AndTheyAreProvedHere()
    {
        var lib = (await AnalyzerTestHarness.AnalyzeWithReferencesAsync(Library, null, null, null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();
        Assert.DoesNotContain(lib, d => d.Id is "VER211" or "VER212" || d.Severity == DiagnosticSeverity.Error);

        var diags = await AnalyzeWithLibrary("""
            public static int UseLen(int x) { Spec.Ensures<int>(r => r == 2); return Api.Len(ImmutableArray.Create(x, x)); }
            public static int UseMk(int a) { Spec.Ensures<int>(r => r == a); return Api.Mk(a, 5).Lo; }
            public static decimal Add(Quantity<Meters> a, Quantity<Meters> b)
            {
                Spec.Requires(a.Value <= 10m && b.Value <= 10m);
                Spec.Ensures<decimal>(r => r == a.Value + b.Value && r >= 0m);
                return (a + b).Value;
            }
            public static Quantity<Meters> Make(decimal v) { Spec.Requires(v >= 0m); return new Quantity<Meters>(v); }
            public static int Grown(Box<string> b) { Spec.Requires(b != null && b.Size < 100); Spec.Ensures<int>(r => r == b.Size + 1); return Api.Grow(b).Size; }
            public static bool Same(Interval<int> a, Interval<int> b) { Spec.Ensures<bool>(r => r == (a.Lo == b.Lo && a.Hi == b.Hi)); return a == b; }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task GenericLibrary_PreconditionsAndRules_AreCheckedHere()
    {
        var diags = await AnalyzeWithLibrary("""
            public static int LenOfAny(ImmutableArray<string> xs) => Api.Len(xs);
            public static decimal AddAny(Quantity<Meters> a, Quantity<Meters> b) => (a + b).Value;
            public static Quantity<Meters> MakeAny(decimal v) => new Quantity<Meters>(v);
            public static int GrowAny(Box<string> b) { Spec.Requires(b != null); return Api.Grow(b).Size; }
            """);
        AssertRejected(diags, "VER102", "Not default.");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Caller.AddAny") && d.GetMessage().Contains("Small."));
        AssertRejected(diags, "VER102", "Never negative.");
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Caller.GrowAny") && d.GetMessage().Contains("Small."));
    }
}
