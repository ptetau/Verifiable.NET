using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>How null of a reference type is modelled and checked (#150).</summary>
public class NullReferenceModelTests
{
    private const string Types = """
        [Verifiable]
        public sealed record BoolFlag(bool Value)
        {
            public BoolFlag Flip() => new BoolFlag(!Value);
        }
        public sealed class Cell
        {
            public readonly int N;
            public Cell(int n) { N = n; }
        }
        public sealed record Outer(Cell Inner);
        public sealed record Acc(int N);
        public sealed record UnitTag;
        public readonly record struct Holder(BoolFlag? Flag);
        """;

    [Fact]
    public async Task NullIsNotOneOfAFiniteRecordsValues()
    {
        // As a constant of the record's sort, null had to be BoolFlag(false) once BoolFlag(true) was built.
        await Check("""
            public static bool Steal(BoolFlag? f)
            {
                Spec.Ensures<bool>(r => r);
                var t = new BoolFlag(true);
                if (f == null) return t.Value;
                return f.Value;
            }
            """, "VER102");
    }

    [Fact]
    public async Task ARecordWithNoFieldsIsNotNull()
    {
        await Check("""
            public static bool Fresh()
            {
                Spec.Ensures<bool>(r => r);
                UnitTag? a = new UnitTag();
                return a != null;
            }
            """);
    }

    [Fact]
    public async Task ARecordWithNoFieldsCanStillBeNull()
    {
        await Check("""
            public static bool NeverNull(UnitTag? a)
            {
                Spec.Ensures<bool>(r => r);
                var t = new UnitTag();
                return a == t;
            }
            """, "VER102");
    }

    [Fact]
    public async Task APropertyPatternDoesNotMatchNull()
    {
        await Check("""
            public static bool Matches(BoolFlag? f)
            {
                Spec.Ensures<bool>(r => r);
                return f is { };
            }
            """, "VER102");
    }

    [Fact]
    public async Task APropertyPatternMatchesOnlyNonNull()
    {
        await Check("""
            public static bool Matches(BoolFlag? f)
            {
                Spec.Ensures<bool>(r => r == (f != null && f.Value));
                return f is { Value: true };
            }
            """);
    }

    [Fact]
    public async Task AReferenceFieldOfADefaultStructIsNull()
    {
        await Check("""
            public static bool DefaultIsNull()
            {
                Spec.Ensures<bool>(r => r);
                Holder h = default;
                return h.Flag == null;
            }
            """);
    }

    // ---- #150 item 2: a dereference must have its receiver proved non-null ----

    [Theory]
    [InlineData("if (r == null) return r.Value == r.Value; return true;")]
    [InlineData("if (r2 > 0) return r.Value == r.Value; return true;")]
    [InlineData("BoolFlag nonNull = r!; return nonNull.Value == nonNull.Value;")]
    [InlineData("BoolFlag nonNull = r!; var c = nonNull with { Value = true }; return c.Value;")]
    [InlineData("return r!.Value == r!.Value;")]
    [InlineData("return r!.Equals(r);")]
    [InlineData("return r!.Flip().Value || true;")]
    public async Task ADereferenceThatMayMeetNullIsRefuted(string body)
    {
        await Check($$"""
            public static bool Read(BoolFlag? r, int r2)
            {
                Spec.Ensures<bool>(x => x);
                {{body}}
            }
            """, "VER102", single: false);
    }

    [Theory]
    [InlineData("if (xs is null) { foreach (var x in xs) n++; }")]
    [InlineData("if (xs2 > 0) { foreach (var x in xs) n++; }")]
    public async Task AForeachOverACollectionThatMayBeNullIsRefuted(string loop)
    {
        // A collection has no null case of its own: a possibly-null source is checked against the null constant, under
        // the path condition, not by looking for its name there.
        await Check($$"""
            public static int Count(System.Collections.Immutable.ImmutableList<int>? xs, int xs2)
            {
                Spec.Ensures<int>(r => true);
                var n = 0;
                {{loop}}
                return n;
            }
            """, "VER102", single: false);
    }

    [Fact]
    public async Task AFieldReadThatMayMeetNullIsRefuted()
    {
        await Check("""
            public static bool Read(Cell? b)
            {
                Spec.Ensures<bool>(r => r);
                return b!.N == b!.N;
            }
            """, "VER102", single: false);
    }

    [Theory]
    [InlineData("if (r == null || r2 < 0) return true; var c = r with { Value = true }; return c.Value && (r.Value || true);")]
    [InlineData("if (r is null) return true; BoolFlag q = r; return q.Flip().Value == !q.Value;")]
    [InlineData("return r is { Value: true } || r == null || !r.Value;")]
    [InlineData("return (r?.Value ?? true) || true;")]
    public async Task ADereferenceUnderARealNullCheckIsProved(string body)
    {
        await Check($$"""
            public static bool Read(BoolFlag? r, int r2)
            {
                Spec.Ensures<bool>(x => x);
                {{body}}
            }
            """);
    }

    [Fact]
    public async Task ANonNullableParameterAndItsFieldsAreTrusted()
    {
        await Check("""
            public static int Read(Outer o)
            {
                Spec.Ensures<int>(r => r == o.Inner.N);
                return o.Inner.N;
            }
            """);
    }

    [Fact]
    public async Task ALoopAccumulatorStaysNonNull()
    {
        await Check("""
            public static int Count(int n)
            {
                Spec.Requires(n >= 0 && n <= 100);
                Spec.Ensures<int>(r => r == n);
                var acc = new Acc(0);
                Acc typed = new Acc(0);
                for (var i = 0; i < n; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= n && acc.N == i && typed.N == i);
                    Spec.Decreases(n - i);
                    acc = new Acc(acc.N + 1);
                    typed = new Acc(typed.N + 1);
                }
                return acc.N;
            }
            """);
    }

    [Fact]
    public async Task ALoopThatStoresNullInANonNullableLocalIsRefuted()
    {
        await Check("""
            public static int Count(int n, Acc? maybe)
            {
                Spec.Requires(n >= 0 && n <= 100);
                Spec.Ensures<int>(r => true);
                Acc typed = new Acc(0);
                var total = 0;
                for (var i = 0; i < n; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= n);
                    Spec.Decreases(n - i);
                    total = typed.N;
                    typed = maybe!;
                }
                return total;
            }
            """, "VER102", single: false);
    }

    private static async Task Check(string methods, string? expected = null, bool single = true)
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync($$"""
            #nullable enable
            using Verifiable.Contracts;
            {{Types}}
            [Verifiable]
            public static class C
            {
                {{methods}}
            }
            """, new VerifiableSmtAnalyzer());
        var failures = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "AD0001" or "VER104");
        if (expected is null)
            Assert.Empty(failures);
        else if (single)
            Assert.Equal(expected, Assert.Single(failures).Id);
        else
        {
            Assert.NotEmpty(failures);
            Assert.All(failures, d => Assert.Equal(expected, d.Id));
        }
    }
}
