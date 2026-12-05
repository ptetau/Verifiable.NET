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
        using System.Collections.Generic;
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
    public async Task NullTestOnATypeParameter_IsNotAssumedFalse()
    {
        // #228 models `is null` on T: IsNull<string>(null) is true, so this claim is refuted (it was refused before).
        var diags = await Analyze("", """
            public static bool IsNull<T>(T a) { Spec.Ensures<bool>(r => !r); return a is null; }
            """);
        AssertRejected(diags, "VER102", "Postcondition");
    }

    [Fact]
    public async Task NullTestOnATypeParameter_IsModelledPerTypeArgument()
    {
        var diags = await Analyze("public readonly record struct Pt(int X, int Y);", """
            internal static bool IsNull<T>(T a) => a is null;
            internal static bool NotNull<T>(T a) => a is not null;
            internal static T Or<T>(T a, T b) => a ?? b;

            internal static bool Agrees<T>(T a) { Spec.Ensures<bool>(r => r == (a is null) && r != NotNull(a)); return IsNull(a); }
            public static bool OfStruct<T>(T a) where T : struct { Spec.Ensures<bool>(r => !r); return IsNull(a); }
            public static bool OfInt(int x) { Spec.Ensures<bool>(r => !r); return IsNull(x); }
            public static bool OfPoint(Pt p) { Spec.Ensures<bool>(r => !r); return IsNull(p); }
            public static bool OfNullable(int? x) { Spec.Ensures<bool>(r => r == !x.HasValue); return IsNull(x); }
            public static bool OfString(string? s) { Spec.Ensures<bool>(r => r == (s == null)); return IsNull(s); }
            public static bool OfDefault() { Spec.Ensures<bool>(r => r); return IsNull<string?>(default); }
            public static int OrInt(int x) { Spec.Ensures<int>(r => r == x); return Or(x, 3); }
            public static int? OrNullable(int? x) { Spec.Ensures<int?>(r => r == (x ?? 3)); return Or(x, 3); }
            public static string OrString(string? s) { Spec.Ensures<string>(r => r == (s ?? "a")); return Or(s, "a")!; }
            """);
        AssertProved(diags);
    }

    [Theory]
    [InlineData("public static bool W(int? x) { Spec.Ensures<bool>(r => !r); return IsNull(x); }")]
    [InlineData("public static bool W(string? s) { Spec.Ensures<bool>(r => !r); return IsNull(s); }")]
    [InlineData("public static bool W<T>(T a) where T : class { Spec.Ensures<bool>(r => !r); return IsNull(a); }")]
    [InlineData("public static bool W<T>() { Spec.Ensures<bool>(r => r); return IsNull(default(T)); }")]
    [InlineData("public static bool W<T>() { Spec.Ensures<bool>(r => !r); return IsNull(default(T)); }")]
    public async Task NullTestOnATypeParameter_ProvesNoMoreThanTheTypeArgumentSays(string body)
    {
        var diags = await Analyze("", "internal static bool IsNull<T>(T a) => a is null;\n" + body);
        AssertRejected(diags, "VER102", "Postcondition");
    }

    [Fact]
    public async Task ConstantOtherThanNullOnATypeParameter_IsStillRefused()
    {
        var diags = await Analyze("", """
            public static bool IsZero<T>(T a) { Spec.Ensures<bool>(r => !r); return a is 0; }
            """);
        AssertRejected(diags, "VER101", "on a value of the type parameter 'T'");
    }

    // ----- Equality of a type argument ---------------------------------------------------------------------------------

    private const string Same = """
        internal static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);
        internal static bool Eq<T>(T a, T b) where T : IEquatable<T> { Spec.Requires(a is not null); return a.Equals(b); }
        """;

    [Fact]
    public async Task DefaultEquality_RunsTheEqualsOfTheTypeArgument()
    {
        // Measured on .NET 8 to 11: EqualityComparer<double>.Default.Equals(NaN, NaN) and double.NaN.Equals(double.NaN)
        // are true (unlike NaN == NaN), -0.0 equals 0.0, two null strings or Nullables are equal, strings compare ordinally.
        var diags = await Analyze("public readonly record struct Pt(int X, int Y);\npublic sealed record Name(string First, double Score);", Same + """
            public static bool NaNs(double x) { Spec.Ensures<bool>(r => r); return Same(x, x); }
            public static bool NaNsDirect(double x) { Spec.Ensures<bool>(r => r); return EqualityComparer<double>.Default.Equals(x, x); }
            public static bool NotOperator(double x) { Spec.Ensures<bool>(r => r == (x == x || double.IsNaN(x))); return Same(x, x); }
            public static bool Zeros() { Spec.Ensures<bool>(r => r); return Same(-0.0, 0.0) && Same(-0.0f, 0.0f); }
            public static bool Floats(float a, float b) { Spec.Ensures<bool>(r => r == (a == b || (float.IsNaN(a) && float.IsNaN(b)))); return Same(a, b); }
            public static bool Strings(string? a, string? b) { Spec.Ensures<bool>(r => r == (a == b)); return Same(a, b); }
            public static bool Nullables(int? a, int? b) { Spec.Ensures<bool>(r => r == (a == b)); return Same(a, b); }
            public static bool Decimals() { Spec.Ensures<bool>(r => r); return Same(1.0m, 1.00m); }
            public static bool Points(Pt a, Pt b) { Spec.Ensures<bool>(r => r == (a.X == b.X && a.Y == b.Y)); return Same(a, b); }
            public static bool Names(Name? a) { Spec.Ensures<bool>(r => r); return Same(a, a); }
            public static bool Equatable(double x) { Spec.Ensures<bool>(r => r); return Eq(x, x); }
            public static bool EquatableStrings(string a, string? b) { Spec.Requires(a != null); Spec.Ensures<bool>(r => r == (a == b)); return Eq(a, b); }
            internal static bool Either<T>(T a, T b, T c) => Same(a, b) || Same(a, c);
            public static bool Forwarded(int a, int b) { Spec.Ensures<bool>(r => r == (a == b)); return Either(a, b, b); }
            """);
        AssertProved(diags);
    }

    [Theory]
    [InlineData("public static bool W(double x) { Spec.Ensures<bool>(r => r == (x == x)); return Same(x, x); }")]
    [InlineData("public static bool W(double x, double y) { Spec.Ensures<bool>(r => r == (x == y)); return EqualityComparer<double>.Default.Equals(x, y); }")]
    [InlineData("internal static bool W<T>(T a) { Spec.Ensures<bool>(r => r); return Same(a, a); }")]
    [InlineData("internal static bool W<T>(T a, T b) { Spec.Ensures<bool>(r => r == Same(b, a)); return Same(a, b); }")]
    public async Task DefaultEquality_ProvesNoMoreThanTheTypeArgumentSays(string body)
    {
        var diags = await Analyze("", Same + body);
        AssertRejected(diags, "VER102", "Postcondition");
    }

    [Fact]
    public async Task EquatableOnATypeParameter_NeedsItsReceiverNotNull()
    {
        // A null string or record receiver throws NullReferenceException.
        var diags = await Analyze("", """
            internal static bool Eq<T>(T a, T b) where T : IEquatable<T> => a.Equals(b);
            """);
        AssertRejected(diags, "VER102", "Receiver must be non-null");
    }

    [Theory]
    [InlineData("public sealed class C { }", "public static bool W(C a, C b) => Same(a, b);", "'C' is not one")]
    [InlineData("public record R(int X);", "public static bool W(R a, R b) => Same(a, b);", "'R' is not one")]
    [InlineData("public sealed class C { }", "internal static bool Fwd<T>(T a, T b) => Same(a, b);\npublic static bool W(C a, C b) => Fwd(a, b);", "'C' is not one")]
    [InlineData("public sealed class C { }", "public static bool W(C a, C b) => EqualityComparer<C>.Default.Equals(a, b);", "Equality on 'C' cannot be modeled")]
    [InlineData("", "public static bool W<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);", "compares values of type parameter 'T'")]
    [InlineData("", "public static bool W<T>(T a, T b) => Same(a, b);", "compares values of type parameter 'T'")]
    public async Task DefaultEquality_IsRefusedWhereTheModelDoesNotHoldIt(string types, string body, string text)
    {
        // A class compares by reference (or by an Equals the model does not know), an unsealed record may be a derived one,
        // and a method other assemblies can call may be given any of them.
        var diags = await Analyze(types, Same + body);
        AssertRejected(diags, "VER101", text);
    }

    [Fact]
    public async Task BlockBodiedGenericHelper_IsUsedThroughItsContract_AsANonGenericOneIs()
    {
        // As for a non-generic helper, a block body is not expanded at the call: its contract is what the caller knows.
        var diags = await Analyze("", """
            internal static int Len<T>(ImmutableArray<T> xs) { Spec.Requires(!xs.IsDefault); Spec.Ensures<int>(r => r == xs.Length); var n = xs.Length; return n; }
            internal static int LenInt(ImmutableArray<int> xs) { Spec.Requires(!xs.IsDefault); Spec.Ensures<int>(r => r == xs.Length); var n = xs.Length; return n; }
            public static int Use(ImmutableArray<int> xs) { Spec.Requires(!xs.IsDefault); Spec.Ensures<int>(r => r == xs.Length); return Len(xs); }
            public static int UseInt(ImmutableArray<int> xs) { Spec.Requires(!xs.IsDefault); Spec.Ensures<int>(r => r == xs.Length); return LenInt(xs); }
            public static int Unmet(ImmutableArray<string> xs) => Len(xs);
            """);
        AssertRejected(diags, "VER102", "X.Unmet");
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && !d.GetMessage().Contains("X.Unmet"));

        var generic = await Analyze("", """
            internal static T Pick<T>(T a, T b) { var r = a; return r; }
            public static int Use(int x, int y) { Spec.Ensures<int>(r => r == x); return Pick(x, y); }
            """);
        var plain = await Analyze("", """
            internal static int Pick(int a, int b) { var r = a; return r; }
            public static int Use(int x, int y) { Spec.Ensures<int>(r => r == x); return Pick(x, y); }
            """);
        AssertRejected(generic, "VER102", "Postcondition");
        AssertRejected(plain, "VER102", "Postcondition");
    }

    [Fact]
    public async Task GenericPostconditionOnAGenericType_IsCheckedPerInstantiation()
    {
        var diags = await Analyze("public sealed record Box<T>(T Item, int Size);", """
            internal static Box<T> Grow<T>(Box<T> b) { Spec.Requires(b != null && b.Size < 100); Spec.Ensures<Box<T>>(r => r != null && r.Size == b.Size + 1); return b with { Size = b.Size + 1 }; }
            internal static Box<T> Wrap<T>(Box<T> b) { Spec.Requires(b != null && b.Size < 50); return Grow(b); }
            public static int Use(Box<int> b) { Spec.Requires(b != null && b.Size < 10); Spec.Ensures<int>(r => r == b.Size + 1); return Wrap(b).Size; }
            """);
        AssertProved(diags);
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

    // Names a library's type parameters share with each other, or with the caller's, must not change what a stub means.
    private const string ShadowingLibrary = """
        using System;
        using Verifiable.Contracts;

        namespace Lib;

        [Verifiable]
        public readonly record struct Pair<T, U>(T First, U Second);

        [Verifiable]
        public sealed record Box<T>(T Item, int Size)
        {
            #pragma warning disable CS0693 // a method type parameter with the name of the type's
            public int Count<T>(T x) { Spec.Requires(Size < 100, "Small."); Spec.Ensures<int>(r => r == Size + 1, "One more."); return Size + 1; }
            public Box<T> Rebox<T>(T x) { Spec.Requires(Size < 100, "Small."); Spec.Ensures<Box<T>>(r => r != null && r.Size == Size, "Same size."); return new Box<T>(x, Size); }
            #pragma warning restore CS0693
        }

        [Verifiable]
        public static class Outer<T>
        {
            #pragma warning disable CS0693
            [Verifiable]
            public sealed record Inner<T>(T Value, int N)
            {
                [Invariant("Non-negative.")] public bool NonNegative => N >= 0;
                public static Inner<T> Make(T v, int n) { Spec.Requires(n >= 0 && n < 100, "Small."); Spec.Ensures<Inner<T>>(r => r != null && r.N == n + 1, "One more."); return new Inner<T>(v, n + 1); }
            }
            #pragma warning restore CS0693
        }

        [Verifiable]
        public static class Api
        {
            public static Pair<T, U> Mk<T, U>(T a, U b) => new Pair<T, U>(a, b);
            public static Box<T> Wrap<T>(T a, int n) { Spec.Requires(n >= 0 && n < 100, "Small."); Spec.Ensures<Box<T>>(r => r != null && r.Size == n + 1, "Grown."); return new Box<T>(a, n + 1); }
        }
        """;

    private static async Task<Diagnostic[]> AnalyzeWithShadowingLibrary(string body) =>
        (await AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            {{Usings}}
            using Lib;
            namespace App;
            [Verifiable]
            public static class Caller
            {
                {{body}}
            }
            """, [AnalyzerTestHarness.CompileLibraryReference(ShadowingLibrary, "Lib")], null, null,
            new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    [Fact]
    public async Task GenericLibrary_WithTypeParametersOfOneName_ExportsItsContracts()
    {
        // #228: a method type parameter hiding the type's, and a nested type's hiding its container's, were refused export.
        var lib = (await AnalyzerTestHarness.AnalyzeWithReferencesAsync(ShadowingLibrary, null, null, null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();
        Assert.DoesNotContain(lib, d => d.Id is "VER211" or "VER212" || d.Severity == DiagnosticSeverity.Error);

        var diags = await AnalyzeWithShadowingLibrary("""
            public static Box<T> Map<T>(T a) { Spec.Ensures<Box<T>>(r => r != null && r.Size == 3); return Api.Wrap(a, 2); }
            public static int UseMap(int x) { Spec.Ensures<int>(r => r == 3); return Map(x).Size; }
            public static Pair<U, T> Swap<T, U>(T a, U b) => Api.Mk(b, a);
            public static int UseSwap(int x, string s) { Spec.Ensures<int>(r => r == x); return Swap(x, s).Second; }
            public static Pair<U, T> SwapExplicit<T, U>(T a, U b) => Api.Mk<U, T>(b, a);
            public static string UseSwapExplicit(int x, string s) { Spec.Ensures<string>(r => r == s); return SwapExplicit(x, s).First; }
            public static int Twice<T>(T a) { Spec.Ensures<int>(r => r == 6); return Api.Wrap(Api.Wrap(a, 2), 5).Size; }
            public static int Count(Box<string> b, int x) { Spec.Requires(b != null && b.Size < 50); Spec.Ensures<int>(r => r == b.Size + 1); return b.Count(x); }
            public static int CountOpen<T>(Box<T> b, string x) { Spec.Requires(b != null && b.Size < 50); Spec.Ensures<int>(r => r == b.Size + 1); return b.Count(x); }
            public static int Rebox(Box<string> b, int x) { Spec.Requires(b != null && b.Size < 50); Spec.Ensures<int>(r => r == b.Size); return b.Rebox(x).Size; }
            public static int Inner(string v, int n) { Spec.Requires(n >= 0 && n < 50); Spec.Ensures<int>(r => r == n + 1); return Outer<int>.Inner<string>.Make(v, n).N; }
            """);
        AssertProved(diags);
    }

    [Theory]
    [InlineData("public static Box<T> Map<T>(T a) { Spec.Ensures<Box<T>>(r => r != null && r.Size == 4); return Api.Wrap(a, 2); }", "Postcondition")]
    [InlineData("public static Pair<U, T> Swap<T, U>(T a, U b) => Api.Mk<U, T>(b, a);\npublic static int Use(int x, int y) { Spec.Ensures<int>(r => r == x); return Swap(x, y).First; }", "Postcondition")]
    [InlineData("public static int Count(Box<string> b, int x) { Spec.Requires(b != null && b.Size < 50); Spec.Ensures<int>(r => r == b.Size); return b.Count(x); }", "Postcondition")]
    [InlineData("public static int Count(Box<string> b, int x) { Spec.Requires(b != null); return b.Count(x); }", "Small.")]
    [InlineData("public static int Inner(string v, int n) => Outer<int>.Inner<string>.Make(v, n).N;", "Small.")]
    public async Task GenericLibrary_WithTypeParametersOfOneName_IsNotTrustedBeyondItsContracts(string body, string text)
    {
        var diags = await AnalyzeWithShadowingLibrary(body);
        AssertRejected(diags, "VER102", text);
    }
}
