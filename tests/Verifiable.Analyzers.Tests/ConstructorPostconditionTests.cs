using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #116. A constructor's <c>Spec.Ensures</c> / <c>Spec.EnsuresWhen</c> used to be accepted without being checked.
/// They are now proved where the body ends, about the object it built (<c>this</c> there, which is also the "result"
/// of <c>Spec.Ensures&lt;T&gt;</c> with <c>T</c> the type), and then assumed at <c>new</c>, at <c>: this(...)</c> and
/// <c>: base(...)</c>, and in other assemblies through the exported metadata. A void method's postconditions are
/// checked at its end the same way.
/// </summary>
public class ConstructorPostconditionTests
{
    private static async Task<Diagnostic[]> Analyze(string types) =>
        (await AnalyzerTestHarness.AnalyzeAsync(
            $$"""
            using Verifiable.Contracts;
            namespace Sample;

            {{types}}
            """,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static async Task AssertClean(string types)
    {
        var diags = await Analyze(types);
        Assert.True(diags.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    private static async Task AssertRefuted(string types, string because)
    {
        var diags = await Analyze(types);
        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains(because)),
            $"expected VER102 ({because}), got:\n" + Show(diags));
    }

    [Fact]
    public Task FalsePostcondition_IsRefuted() => AssertRefuted("""
        [Verifiable]
        public sealed record P
        {
            public int X { get; }
            public P(int x)
            {
                Spec.Ensures(X == 5, "X is five.");
                X = x;
            }
        }
        """, "X is five.");

    [Fact]
    public Task TruePostcondition_IsProved() => AssertClean("""
        [Verifiable]
        public sealed record P
        {
            public int X { get; }
            public P(int x)
            {
                Spec.Requires(x > 0 && x < 1000, "Small and positive.");
                Spec.Ensures(X == x + 1, "X is one more.");
                Spec.Ensures(X > 1, "X is above one.");
                X = x + 1;
            }
        }
        """);

    [Fact]
    public async Task GenericForm_TheResultIsTheObjectBuilt()
    {
        const string type = """
            [Verifiable]
            public sealed record P
            {
                public int X { get; }
                public P(int x)
                {
                    Spec.Requires(x > 0 && x < 1000, "Small and positive.");
                    Spec.Ensures<P>(p => p.X > LIMIT, "X is large.");
                    X = x;
                }
            }
            """;
        await AssertRefuted(type.Replace("LIMIT", "1"), "X is large.");
        await AssertClean(type.Replace("LIMIT", "0"));
    }

    [Fact]
    public async Task GenericForm_OfAnotherType_IsAnError()
    {
        var diags = await Analyze("""
            [Verifiable]
            public sealed record P
            {
                public int X { get; }
                public P(int x)
                {
                    Spec.Ensures<int>(r => r > 0, "Wrong type.");
                    X = x;
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task EnsuresWhen_IsCheckedUnderItsGuard()
    {
        const string type = """
            [Verifiable]
            public sealed record P
            {
                public int X { get; }
                public P(int x)
                {
                    Spec.Requires(x > -1000 && x < 1000, "Small.");
                    Spec.EnsuresWhen(x > 0, X > LIMIT, "Positive in, positive out.");
                    if (x > 0) X = x; else X = -x;
                }
            }
            """;
        await AssertRefuted(type.Replace("LIMIT", "1"), "Positive in, positive out.");
        await AssertClean(type.Replace("LIMIT", "0"));
    }

    [Fact]
    public Task EarlyReturn_IsAnEndToo() => AssertRefuted("""
        [Verifiable]
        public sealed record P
        {
            public int X { get; }
            public P(int n)
            {
                Spec.Ensures(X == 4, "X ends as four.");
                X = 3;
                if (n > 0) return;
                X = 4;
            }
        }
        """, "X ends as four.");

    [Fact]
    public Task FieldStoredInALoop_IsNotKnownAfterIt() => AssertRefuted("""
        [Verifiable]
        public sealed record P
        {
            public int X { get; }
            public P(int n)
            {
                Spec.Requires(n >= 0 && n < 100, "Small.");
                Spec.Ensures(X == 0, "X stays zero.");
                X = 0;
                for (var i = 0; i < n; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= n, "In range.");
                    Spec.Decreases(n - i, "Counts down.");
                    X = i;
                }
            }
        }
        """, "X stays zero.");

    [Fact]
    public Task FieldSetByABaseConstructorWithoutPostconditions_IsNotKnown() => AssertRefuted("""
        [Verifiable]
        public record Base
        {
            public int X { get; }
            public Base(int x) { X = x + 1; }
        }

        [Verifiable]
        public sealed record D : Base
        {
            public D(int y) : base(y) { Spec.Ensures(X == y, "X is y."); }
        }
        """, "X is y.");

    [Fact]
    public async Task BaseConstructorPostcondition_IsAssumedAfterTheBaseCall()
    {
        const string types = """
            [Verifiable]
            public record Base
            {
                public int X { get; }
                public Base(int x)
                {
                    Spec.Requires(x > 0, "Positive.");
                    Spec.Ensures(X == x, "X is x.");
                    X = x;
                }
            }

            [Verifiable]
            public sealed record D : Base
            {
                public int Y { get; }
                public D(int y) : base(y)
                {
                    Spec.Requires(y > 0 && y < 100, "Small.");
                    Spec.Ensures(X == y + OFFSET && Y == 2 * y, "Both are known.");
                    Y = 2 * y;
                }
            }
            """;
        await AssertClean(types.Replace("OFFSET", "0"));
        await AssertRefuted(types.Replace("OFFSET", "1"), "Both are known.");
    }

    [Fact]
    public async Task ChainedConstructorPostcondition_IsAssumedAfterTheThisCall()
    {
        const string types = """
            [Verifiable]
            public sealed record T
            {
                public int X { get; }
                public int Y { get; }
                public T(int x, int y)
                {
                    Spec.Ensures(X == x && Y == y, "Copies both.");
                    X = x;
                    Y = y;
                }
                public T(int x) : this(ARGS) { Spec.Ensures(X == Y, "Both the same."); }
            }
            """;
        await AssertClean(types.Replace("ARGS", "x, x"));
        await AssertRefuted(types.Replace("ARGS", "x, 2"), "Both the same.");
    }

    [Fact]
    public Task PostconditionIsAssumedAtNew() => AssertClean("""
        [Verifiable]
        public sealed record P
        {
            public int X { get; }
            public P(int x)
            {
                Spec.Requires(x > 0 && x < 1000, "Small and positive.");
                Spec.Ensures(X > 1, "X is above one.");
                X = x + 1;
            }
        }

        [Verifiable]
        public static class Use
        {
            public static int Half(int x)
            {
                Spec.Requires(x > 0 && x < 1000, "Small and positive.");
                return 100 / (new P(x).X - 1);
            }
        }
        """);

    [Fact]
    public async Task VoidMethodPostcondition_IsCheckedAtItsEnd()
    {
        const string type = """
            [Verifiable]
            public static class V
            {
                public static void Check(int x)
                {
                    Spec.Requires(x > 0, "Positive.");
                    Spec.Ensures(x > LIMIT, "Still positive.");
                }
            }
            """;
        await AssertRefuted(type.Replace("LIMIT", "1"), "Still positive.");
        await AssertClean(type.Replace("LIMIT", "0"));
    }

    private const string Library = """
        using Verifiable.Contracts;

        namespace Lib;

        [Verifiable]
        public record Base
        {
            public Base(int size)
            {
                Spec.Requires(size > 0, "A base has a size.");
                Spec.Ensures(Size == size, "The size is kept.");
                Size = size;
            }

            public int Size { get; }
        }

        [Verifiable]
        public record Hidden
        {
            public Hidden(int size)
            {
                Spec.Ensures(Fits(Size), "The size fits.");
                Size = size > 0 && size < 100 ? size : 1;
            }

            private static bool Fits(int size) => size > 0 && size < 100;

            public int Size { get; }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> Derive(string type) => AnalyzerTestHarness.AnalyzeWithReferencesAsync(
        $$"""
        using Verifiable.Contracts;

        namespace App;

        [Verifiable]
        {{type}}
        """,
        [AnalyzerTestHarness.CompileLibraryReference(Library, "Lib")],
        null,
        null,
        new VerifiableGatekeeperAnalyzer(),
        new VerifiableSmtAnalyzer());

    [Fact]
    public async Task ExportedConstructorPostcondition_IsAssumedInAnotherAssembly()
    {
        var kept = await Derive("""
            public sealed record Sized : Lib.Base
            {
                public Sized(int n) : base(n)
                {
                    Spec.Requires(n > 0, "Positive.");
                    Spec.Ensures(Size == n, "The base keeps the size.");
                }
            }
            """);
        Assert.True(kept.All(d => d.Id != "AD0001" && d.Id != "VER104" && d.Severity != DiagnosticSeverity.Error), Show(kept.ToArray()));

        var wrong = await Derive("""
            public sealed record Sized : Lib.Base
            {
                public Sized(int n) : base(n)
                {
                    Spec.Requires(n > 0 && n < 1000, "Small.");
                    Spec.Ensures(Size == n + 1, "Off by one.");
                }
            }
            """);
        Assert.Contains(wrong, d => d.Id == "VER102" && d.GetMessage().Contains("Off by one."));
    }

    [Fact]
    public async Task UnexportedConstructorPostcondition_IsReportedAndNotAssumed()
    {
        var library = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(
            Library, null, null, null, new VerifiableGatekeeperAnalyzer());
        var dropped = Assert.Single(library, d => d.Id == "VER212");
        Assert.Contains("Fits(Size)", dropped.GetMessage());
        Assert.Contains("Hidden.Hidden(int)", dropped.GetMessage());

        var diags = await Derive("""
            public sealed record Sub : Lib.Hidden
            {
                public Sub(int n) : base(n) { Spec.Ensures(Size > 0, "Relies on the dropped postcondition."); }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage().Contains("Relies on the dropped postcondition."));
    }
}
