using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #108. What runs before a constructor's body is checked like the body: a primary constructor's base call
/// (<c>record D() : Base(0)</c>) against the base constructor's preconditions, with the parameters' types as premises
/// (an explicit <c>: base(...)</c> or <c>: this(...)</c> already was, with the constructor's own <c>Spec.Requires</c> as
/// premises), and instance field and property initializers. The object being built is not assumed to keep its type's
/// rules yet.
/// </summary>
public class ConstructorInitializerTests
{
    private const string Base = """
        [Verifiable]
        public record Base
        {
            public int X { get; }

            public Base(int x)
            {
                Spec.Requires(x > 0, "The base needs a positive value.");
                X = x;
            }
        }

        [Verifiable]
        public static class H
        {
            public static int Inv(int n)
            {
                Spec.Requires(n > 0, "A positive divisor.");
                return 100 / n;
            }
        }
        """;

    private static async Task<Diagnostic[]> Analyze(string types) =>
        (await AnalyzerTestHarness.AnalyzeAsync(
            $$"""
            using Verifiable.Contracts;
            namespace Sample;

            {{Base}}

            {{types}}
            """,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer())).ToArray();

    private static async Task AssertClean(string types)
    {
        var diags = await Analyze(types);
        Assert.True(diags.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error),
            string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    private static async Task AssertRefuted(string types, string because)
    {
        var diags = await Analyze(types);
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains(because)),
            $"expected VER102 ({because}), got:\n" + string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}")));
    }

    [Fact]
    public Task PrimaryBaseCall_ConstantBreakingThePrecondition_IsRefuted() => AssertRefuted(
        "[Verifiable] public sealed record D() : Base(0);", "The base needs a positive value.");

    [Fact]
    public Task PrimaryBaseCall_ConstantMeetingThePrecondition_IsClean() => AssertClean(
        "[Verifiable] public sealed record D() : Base(1);");

    [Fact]
    public Task PrimaryBaseCall_UncheckedParameter_IsRefuted() => AssertRefuted(
        "[Verifiable] public sealed record D(int N) : Base(N);", "The base needs a positive value.");

    [Fact]
    public Task PrimaryBaseCall_ParameterTypeRangeIsAPremise() => AssertClean(
        "[Verifiable] public sealed record D(byte B) : Base(B + 1);");

    [Fact]
    public Task PrimaryBaseCall_ArgumentsAreCheckedThemselves() => AssertRefuted(
        "[Verifiable] public sealed record D(byte B) : Base(100 / B);", "Divisor must be non-zero");

    [Fact]
    public Task PrimaryBaseCall_IntoPositionalRecordWithoutPreconditions_IsClean() => AssertClean("""
        [Verifiable] public record P(int A);
        [Verifiable] public sealed record Q(int A, int B) : P(A);
        """);

    [Fact]
    public Task PrimaryBaseCall_OfNonRecordClass_IsChecked() => AssertRefuted("""
        [Verifiable] public class C(int q) : Base(q);
        """, "The base needs a positive value.");

    [Fact]
    public async Task ExplicitBaseCall_IsCheckedWithTheConstructorsPreconditionsAsPremises()
    {
        await AssertRefuted("""
            [Verifiable]
            public sealed record D : Base
            {
                public D(int x) : base(x - 1) { Spec.Requires(x > 0 && x < 1000, "Small."); }
            }
            """, "The base needs a positive value.");
        await AssertClean("""
            [Verifiable]
            public sealed record D : Base
            {
                public D(int x) : base(x - 1) { Spec.Requires(x > 1 && x < 1000, "Small."); }
            }
            """);
    }

    [Fact]
    public async Task ThisCall_IsCheckedWithTheConstructorsPreconditionsAsPremises()
    {
        const string twoArgs = """
            [Verifiable]
            public sealed record T
            {
                public int X { get; }
                public int Y { get; }

                public T(int x, int y)
                {
                    Spec.Requires(y > 0, "Y must be positive.");
                    X = x;
                    Y = y;
                }

            """;
        await AssertRefuted(twoArgs + "    public T(int x) : this(x, 0) { }\n}", "Y must be positive.");
        await AssertClean(twoArgs + "    public T(int x) : this(x, x) { Spec.Requires(x > 0, \"X must be positive.\"); }\n}");
    }

    [Fact]
    public Task ConstructorBody_DoesNotAssumeTheInvariantOfTheObjectItBuilds() => AssertRefuted("""
        [Verifiable]
        public record Plain
        {
            public int X { get; }
            public Plain(int x) { X = x; }
        }

        [Verifiable]
        public sealed record D : Plain
        {
            public int Y { get; }

            public D(int x) : base(x) { Y = 10 / X; }

            [Invariant("X is positive.")]
            public bool Positive() => X > 0;
        }
        """, "Divisor must be non-zero");

    [Fact]
    public async Task PropertyInitializer_IsCheckedWithThePrimaryConstructorsParameters()
    {
        await AssertRefuted("""
            [Verifiable]
            public sealed record D(int N)
            {
                public int Share { get; } = H.Inv(N);
            }
            """, "A positive divisor.");
        await AssertClean("""
            [Verifiable]
            public sealed record D(int N)
            {
                public int Share { get; } = H.Inv(N > 0 ? N : 1);
            }
            """);
    }

    [Fact]
    public Task FieldInitializer_OfTypeWithoutPrimaryConstructor_IsChecked() => AssertRefuted("""
        [Verifiable]
        public sealed record D
        {
            private readonly int _share = H.Inv(0);
            public D(int x) { }
            public int Share => _share;
        }
        """, "A positive divisor.");
}
