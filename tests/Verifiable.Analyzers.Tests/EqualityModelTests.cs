using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Equality and object construction run user code in C# (a declared Equals or operator ==, a constructor body, a
/// property initializer, a computed property). The model follows that code or refuses with VER101; it never replaces
/// it with field-by-field equality or a by-name binding of constructor arguments.
/// </summary>
public class EqualityModelTests
{
    private static async Task<Diagnostic[]> Analyze(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();

    private static async Task AssertClean(string source)
    {
        var diags = await Analyze(source);
        Assert.True(diags.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertRejected(string source, string id, string messagePart)
    {
        var diags = await Analyze(source);
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        Assert.True(diags.Any(d => d.Id == id && d.GetMessage().Contains(messagePart)),
            $"expected {id} containing '{messagePart}', got:\n" + string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    [Fact]
    public async Task RecordWithOwnEquals_NotVerifiable_IsRejected()
    {
        await AssertRejected("""
            using Verifiable.Contracts;
            namespace Sample;

            public sealed record Pair(int A, int B)
            {
                public bool Equals(Pair? other) => other is not null && A == other.A;
                public override int GetHashCode() => A;
            }

            [Verifiable]
            public static class Eq
            {
                public static bool Differ(int a)
                {
                    Spec.Ensures<bool>(r => r == false);
                    return new Pair(a, 1) == new Pair(a, 2);
                }
            }
            """, "VER101", "declares its own Equals");
    }

    [Fact]
    public async Task RecordStructWithOwnEquals_IsModeledAsACallToThatEquals()
    {
        const string template = """
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public readonly record struct Loose(int V)
            {
                public bool Equals(Loose other) => BODY;
                public override int GetHashCode() => 0;
            }

            [Verifiable]
            public static class Eq
            {
                public static bool Same(int a, int b)
                {
                    Spec.Ensures<bool>(r => r == (a == b));
                    return new Loose(a) == new Loose(b);
                }

                public static bool Different(int a, int b)
                {
                    Spec.Ensures<bool>(r => r == (a != b));
                    return new Loose(a) != new Loose(b);
                }
            }
            """;

        await AssertClean(template.Replace("BODY", "V == other.V"));
        var diags = await Analyze(template.Replace("BODY", "true"));
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task UserDefinedEqualityOperator_BodyIsFollowed()
    {
        const string template = """
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public readonly struct Token
            {
                public Token(int id) { Id = id; }
                public int Id { get; }
                public static bool operator ==(Token a, Token b) => BODY;
                public static bool operator !=(Token a, Token b) => !(a == b);
                // A type pattern on `object` cannot be translated, and a method that was not checked is an error (#250).
                [Unverifiable] public override bool Equals(object? obj) => obj is Token t && t == this;
                public override int GetHashCode() => Id;
            }

            [Verifiable]
            public static class Eq
            {
                public static bool Same(int id)
                {
                    Spec.Ensures<bool>(r => r);
                    var t = new Token(id);
                    return t == t;
                }
            }
            """;

        await AssertClean(template.Replace("BODY", "a.Id == b.Id"));
        var diags = await Analyze(template.Replace("BODY", "false"));
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task UserDefinedEqualityOperator_OutsideVerifiableScope_IsRejected()
    {
        await AssertRejected("""
            using Verifiable.Contracts;
            namespace Sample;

            public readonly struct Token
            {
                public Token(int id) { Id = id; }
                public int Id { get; }
                public static bool operator ==(Token a, Token b) => false;
                public static bool operator !=(Token a, Token b) => true;
                public override bool Equals(object? obj) => false;
                public override int GetHashCode() => Id;
            }

            [Verifiable]
            public static class Eq
            {
                public static bool Same(int id)
                {
                    var t = new Token(id);
                    return t == t;
                }
            }
            """, "VER101", "not [Verifiable]");
    }

    [Fact]
    public async Task ImmutableArrayEquality_IsRejected_ButDefaultCheckIsModeled()
    {
        await AssertRejected("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Arrays
            {
                public static bool Same(int x)
                {
                    return ImmutableArray.Create(x) == ImmutableArray.Create(x);
                }
            }
            """, "VER101", "SequenceEqual");

        await AssertRejected("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace Sample;

            public sealed record Holder(ImmutableArray<int> Items);

            [Verifiable]
            public static class Arrays
            {
                public static bool Same(Holder a, Holder b)
                {
                    return a == b;
                }
            }
            """, "VER101", "SequenceEqual");

        await AssertClean("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Arrays
            {
                public static bool IsUnset(ImmutableArray<int> items)
                {
                    Spec.Ensures<bool>(r => r == items.IsDefault);
                    return items == default;
                }

                public static bool IsSet(ImmutableArray<int> items)
                {
                    Spec.Ensures<bool>(r => r == !items.IsDefault);
                    return items != default;
                }
            }
            """);
    }

    [Fact]
    public async Task DateTimeOffsetInsideRecordOrTuple_IsComparedByInstant()
    {
        await AssertClean("""
            using System;
            using Verifiable.Contracts;
            namespace Sample;

            public readonly record struct Stamp(DateTimeOffset At);

            [Verifiable]
            public static class Stamps
            {
                public static bool SameInstant(DateTimeOffset a, DateTimeOffset b)
                {
                    Spec.Requires(a == b);
                    Spec.Ensures<bool>(r => r);
                    return new Stamp(a) == new Stamp(b);
                }

                public static bool SameInstantInTuple(DateTimeOffset a, DateTimeOffset b, int n)
                {
                    Spec.Requires(a == b);
                    Spec.Ensures<bool>(r => r);
                    return (a, n) == (b, n);
                }

                public static bool OtherInstant(DateTimeOffset a, DateTimeOffset b)
                {
                    Spec.Requires(a != b);
                    Spec.Ensures<bool>(r => !r);
                    return new Stamp(a) == new Stamp(b);
                }
            }
            """);
    }

    [Fact]
    public async Task TupleEquality_IsElementWise()
    {
        await AssertClean("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool Same(int a, int b)
                {
                    Spec.Ensures<bool>(r => r == (a == b));
                    return (a, b) == (b, a);
                }

                public static bool Differs(int a, int b, string s)
                {
                    Spec.Ensures<bool>(r => r == (a != b || s != "x"));
                    return (a, s) != (b, "x");
                }

                public static bool OfVariables(int a, int b, int c, int d)
                {
                    Spec.Ensures<bool>(r => r == (a == c && b == d));
                    var left = (a, b);
                    var right = (c, d);
                    return left == right;
                }
            }
            """);

        var wrong = await Analyze("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool OnlyFirst(int a, int b, int c, int d)
                {
                    Spec.Ensures<bool>(r => r == (a == c));
                    return (a, b) == (c, d);
                }
            }
            """);
        Assert.Contains(wrong, d => d.Id == "VER102");
    }

    [Fact]
    public async Task TupleEquality_OfTwoFloatingPointValues_IsIeeeElementWise()
    {
        // (d, 1) == (d, 1) is false in C# for NaN, and != is true (#127). These were refused (VER101) while NaN was not
        // modelled; double is IEEE now, so the false "always equal" claims are refuted with a counterexample.
        foreach (var expr in new[] { "(d, 1) == (d, 1)", "(d, 1) != (d, 1)", "((d, 1), 2) == ((d, 1), 2)", "(d, 1) == (e, 1)" })
        {
            await AssertRejected($$"""
                using Verifiable.Contracts;
                namespace Sample;

                [Verifiable]
                public static class Tuples
                {
                    public static bool Same(double d, double e)
                    {
                        Spec.Ensures<bool>(r => r == true);
                        return {{expr}};
                    }
                }
                """, "VER102", "Postcondition");
        }

        await AssertClean("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool Same(double d)
                {
                    Spec.Ensures<bool>(r => r == !double.IsNaN(d));
                    return (d, 1) == (d, 1);
                }

                public static bool Differ(double d)
                {
                    Spec.Ensures<bool>(r => r == double.IsNaN(d));
                    return ((d, 1), 2) != ((d, 1), 2);
                }

                public static bool Zeros(double d)
                {
                    Spec.Requires(d == 0.0);
                    Spec.Ensures<bool>(r => r == true, "-0.0 == 0.0");
                    return (d, 1) == (-0.0, 1);
                }

                public static bool SameFloat(float f)
                {
                    Spec.Ensures<bool>(r => r == !float.IsNaN(f));
                    var t = (f, 1);
                    return t == t;
                }
            }
            """);
    }

    [Fact]
    public async Task TupleEquality_FloatingPointAgainstConstantOrInteger_IsElementWise()
    {
        await AssertClean("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool Constant(double d, int n)
                {
                    Spec.Ensures<bool>(r => r == (d == 2.5 && n == 1));
                    return (d, n) == (2.5, 1);
                }

                public static bool Widened(int a, double d)
                {
                    Spec.Ensures<bool>(r => r == (a == d));
                    return (a, 1) == (d, 1);
                }
            }
            """);
    }

    [Fact]
    public async Task NestedTupleEquality_IsElementWise()
    {
        await AssertClean("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool Nested(int x, int y, int z)
                {
                    Spec.Ensures<bool>(r => r == (x == y));
                    return ((x, y), z) == ((y, x), z);
                }

                public static bool NestedVariable(int a, int b, int c)
                {
                    Spec.Ensures<bool>(r => r == (a == b));
                    var inner = (a, c);
                    return (inner, 1) == ((b, c), 1);
                }

                public static bool MixedTypes(int a, long b, string s, bool f)
                {
                    Spec.Ensures<bool>(r => r == (a == a && b == b && s == s && f == f));
                    return ((a, b), (s, f)) == ((a, b), (s, f));
                }
            }
            """);

        var wrong = await Analyze("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool Swapped(int x, int y, int z)
                {
                    Spec.Ensures<bool>(r => r == false);
                    return ((x, y), z) == ((y, x), z);
                }
            }
            """);
        Assert.Contains(wrong, d => d.Id == "VER102");
        Assert.DoesNotContain(wrong, d => d.Id == "VER103");
    }

    [Fact]
    public async Task TupleEquality_WithImplicitConversions_IsElementWise()
    {
        await AssertClean("""
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public static class Tuples
            {
                public static bool Widened(int a, long b)
                {
                    Spec.Ensures<bool>(r => r == (a == b && b == a));
                    return (a, b) == (b, a);
                }

                public static bool IntToDouble(int a, double d)
                {
                    Spec.Ensures<bool>(r => r == (a == d));
                    return (a, 1) == (d, 1);
                }
            }
            """);
    }

    [Fact]
    public async Task TupleEquality_WithUserEqualityElement_IsRejected()
    {
        await AssertRejected("""
            using Verifiable.Contracts;
            namespace Sample;

            public readonly struct Token
            {
                public Token(int id) { Id = id; }
                public int Id { get; }
                public static bool operator ==(Token a, Token b) => false;
                public static bool operator !=(Token a, Token b) => true;
                public override bool Equals(object? obj) => false;
                public override int GetHashCode() => Id;
            }

            [Verifiable]
            public static class Tuples
            {
                public static bool Same(int id)
                {
                    var t = new Token(id);
                    return (t, 1) == (t, 1);
                }
            }
            """, "VER101", "cannot be compared");
    }

    [Fact]
    public async Task RecordPropertyThatShadowsAParameter_IsRejected()
    {
        await AssertRejected("""
            using Verifiable.Contracts;
            namespace Sample;

            public sealed record Doubled(int X)
            {
                public int X { get; } = X * 2;
            }

            [Verifiable]
            public static class Shadow
            {
                public static int Get(int n)
                {
                    Spec.Requires(n >= 1 && n <= 1000);
                    Spec.Ensures<int>(r => r == n);
                    return new Doubled(n).X;
                }
            }
            """, "VER101", "plain 'field = expression' assignments");
    }

    [Fact]
    public async Task ExplicitConstructor_StraightLineAssignmentsAreFollowed()
    {
        const string template = """
            using Verifiable.Contracts;
            namespace Sample;

            public readonly struct Clamped
            {
                public readonly int N;
                public Clamped(int n) { N = n < 0 ? 0 : n; }
            }

            public readonly record struct Pair
            {
                public Pair(int a, int b) { A = b; B = a; }
                public int A { get; }
                public int B { get; }
            }

            [Verifiable]
            public static class Ctors
            {
                public static int Clamp(int n)
                {
                    Spec.Ensures<int>(r => r == EXPECTED);
                    return new Clamped(n).N;
                }

                public static int First(int a, int b)
                {
                    Spec.Ensures<int>(r => r == b);
                    return new Pair(a, b).A;
                }
            }
            """;

        await AssertClean(template.Replace("EXPECTED", "(n < 0 ? 0 : n)"));
        var diags = await Analyze(template.Replace("EXPECTED", "n"));
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task ExplicitConstructor_WithBranchOrChaining_IsRejected()
    {
        await AssertRejected("""
            using System;
            using Verifiable.Contracts;
            namespace Sample;

            public readonly struct Positive
            {
                public readonly int N;
                public Positive(int n)
                {
                    if (n < 0) throw new ArgumentOutOfRangeException(nameof(n));
                    N = n;
                }
            }

            [Verifiable]
            public static class Ctors
            {
                public static int Get(int n)
                {
                    Spec.Requires(n >= 0);
                    return new Positive(n).N;
                }
            }
            """, "VER101", "plain 'field = expression' assignments");
    }

    [Fact]
    public async Task ExplicitConstructor_RequiresIsCheckedAtTheCall()
    {
        const string template = """
            using Verifiable.Contracts;
            namespace Sample;

            [Verifiable]
            public readonly record struct Age
            {
                public Age(int years)
                {
                    Spec.Requires(years >= 0);
                    Years = years;
                }
                public int Years { get; }
            }

            [Verifiable]
            public static class Ctors
            {
                public static int Make(int x)
                {
                    REQUIRES
                    return new Age(x).Years;
                }
            }
            """;

        await AssertClean(template.Replace("REQUIRES", "Spec.Requires(x >= 0);"));
        var diags = await Analyze(template.Replace("REQUIRES", ""));
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task ComputedPropertyDivision_IsCheckedAtTheAccess()
    {
        const string template = """
            using Verifiable.Contracts;
            namespace Sample;

            public readonly record struct Ratio(int A, int B)
            {
                public int Quotient => A / B;
            }

            [Verifiable]
            public static class Ratios
            {
                public static int Get(Ratio r)
                {
                    GUARD
                    return r.Quotient;
                }
            }
            """;

        var unguarded = await Analyze(template.Replace("GUARD", "Spec.Ensures<int>(x => true);"));
        Assert.Contains(unguarded, d => d.Id == "VER102" && d.GetMessage().Contains("ivi"));
        Assert.Contains(unguarded, d => d.Id == "VER006");

        var smtClean1 = await AnalyzerTestHarness.AnalyzeAsync(template.Replace("GUARD", "Spec.Requires(r.B > 0);"), new VerifiableSmtAnalyzer());
        Assert.True(smtClean1.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error),
            string.Join("\n", smtClean1.Select(d => $"{d.Id}: {d.GetMessage()}")));

        var smtClean2 = await AnalyzerTestHarness.AnalyzeAsync("""
            using Verifiable.Contracts;
            namespace Sample;

            public readonly record struct Ratio(int A, int B)
            {
                public int Quotient => A / B;
            }

            [Verifiable]
            public static class Ratios
            {
                public static int Safe(Ratio r) => r.B > 0 ? r.Quotient : 0;
            }
            """, new VerifiableSmtAnalyzer());
        Assert.True(smtClean2.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error),
            string.Join("\n", smtClean2.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private const string UnsealedHierarchy = """
        using Verifiable.Contracts;
        namespace Sample;

        public record Base(int X);
        public record Derived(int X, int Y) : Base(X);
        public sealed record Holder(Base Item);
        public abstract record Shape(int Size);
        public sealed record Square(int Size) : Shape(Size);

        [Verifiable]
        public static class Eq
        {
            public static bool Same(Base a, Base b, Holder h, Holder k, Shape s, Shape t)
            {
                Spec.Requires(a is not null && b is not null && h is not null && k is not null && s is not null && t is not null);
                return COMPARE;
            }
        }
        """;

    [Theory]
    [InlineData("a == b")]
    [InlineData("a != b")]
    [InlineData("a.Equals(b)")]
    [InlineData("h == k")]
    [InlineData("(a, 1) == (b, 1)")]
    [InlineData("s == t")]
    public async Task UnsealedRecordEquality_IsRejected(string compare)
    {
        // The compiler's Equals also compares the runtime type and a derived record's fields (#119).
        await AssertRejected(UnsealedHierarchy.Replace("COMPARE", compare), "VER101", "not sealed");
    }

    [Fact]
    public async Task SealedRecordEquality_IsStructural()
    {
        await AssertClean("""
            using Verifiable.Contracts;
            namespace Sample;

            public sealed record Point(int X);
            public record Base(int X);
            public sealed record Derived(int X, int Y) : Base(X);

            [Verifiable]
            public static class Eq
            {
                public static bool Same(Point a, Point b)
                {
                    Spec.Requires(a is not null && b is not null);
                    Spec.Requires(a!.X == b!.X);
                    Spec.Ensures<bool>(r => r);
                    return a == b;
                }

                public static bool SameDerived(Derived a, Derived b)
                {
                    Spec.Requires(a is not null && b is not null);
                    Spec.Requires(a!.X == b!.X && a.Y == b.Y);
                    Spec.Ensures<bool>(r => r);
                    return a == b;
                }

                public static bool Present(Base? a)
                {
                    Spec.Ensures<bool>(r => r == !(a is null));
                    return a != null;
                }

                public static bool Absent(Base? a)
                {
                    Spec.Ensures<bool>(r => r == (a is null));
                    return null == a;
                }
            }
            """);
    }

    [Fact]
    public async Task UnsealedRecordComparedWithNull_IsANullTest()
    {
        // Comparing with null never reaches Equals, so the runtime type plays no part (#119); the test is still exact.
        await AssertRejected("""
            using Verifiable.Contracts;
            namespace Sample;

            public record Base(int X);

            [Verifiable]
            public static class Eq
            {
                public static bool Present(Base? a)
                {
                    Spec.Ensures<bool>(r => r == (a is null));
                    return a != null;
                }
            }
            """, "VER102", "");
    }
}
