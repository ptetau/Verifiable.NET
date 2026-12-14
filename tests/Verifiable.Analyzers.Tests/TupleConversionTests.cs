using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #349: a conversion of a tuple converts each element, a deconstruction converts each part to its target's type, and a
/// <c>foreach</c> converts each item, and C# shows none of these as a conversion operation of its own. Each element's
/// conversion gets the checks a written one gets: a user-defined operator is listed by <see cref="ExecutedCalls"/>
/// (<c>VER006</c> when it is not checked, and an edge of the call graph) and lowered as a call; a narrowing of a number
/// wraps or throws as C# does; any other conversion is refused. The witnesses are in <c>Soundness/Corpus/hiddencalls</c>.
/// </summary>
public class TupleConversionTests
{
    private const string Header = """
        using System;
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        [Verifiable]
        public readonly record struct W(int V)
        {
            [Unverifiable]
            public static implicit operator W(int v) => throw new InvalidOperationException();
        }
        [Verifiable]
        public readonly record struct P(int V)
        {
            public static implicit operator P(int v)
            {
                Spec.Requires(v > 0, "positive");
                Spec.Ensures<P>(r => r.V == v, "keeps it");
                return new P(v);
            }
        }
        [Verifiable]
        public readonly struct Q
        {
            public Q(int v) { V = v; }
            public int V { get; }
            public static implicit operator int(Q q)
            {
                Spec.Requires(q.V > 0, "positive");
                return q.V;
            }
        }
        [Verifiable]
        public static class Demo
        {

        """;

    private static Task<ImmutableArray<Diagnostic>> Analyze(string members) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(Header + members + "\n}\n", [], buildProperties: null, extraGenerators: null,
            new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => $"{d.Id} {d.Severity}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}"));

    private static bool IsError(Diagnostic d) => d.Severity == DiagnosticSeverity.Error && !string.Equals(d.Id, "VER104", StringComparison.Ordinal);

    private static bool Has(ImmutableArray<Diagnostic> diags, string id) => diags.Any(d => IsError(d) && string.Equals(d.Id, id, StringComparison.Ordinal));

    private static void AssertProved(ImmutableArray<Diagnostic> diags) =>
        Assert.False(diags.Any(d => IsError(d) || d.Severity == DiagnosticSeverity.Warning && d.Id.StartsWith("VER", StringComparison.Ordinal)), Show(diags));

    [Theory]
    [InlineData("(int, int) t = (1, 2); (W, int) u = t;")]
    [InlineData("(int, int) t = (1, 2); var u = ((W, int))t;")]
    [InlineData("(int, int) t = (1, 2); (W, int)? u = t;")]
    [InlineData("(int, int)? t = (1, 2); (W, int)? u = t;")]
    [InlineData("(int, (int, int)) t = (1, (2, 3)); (int, (W, int)) u = t;")]
    [InlineData("(int, int) t = (1, 2); (W a, int b) = t;")]
    [InlineData("(int, (int, int)) t = (1, (2, 3)); (int a, (W b, int c)) = t;")]
    [InlineData("(int, (int, int)) t = (1, (2, 3)); (int a, (W, int) b) = t;")]
    [InlineData("(int, int)? t = (1, 2); (W, int) u = t ?? (default(W), 0);")]
    [InlineData("var xs = ImmutableArray.Create(1); foreach (W w in xs) { Spec.LoopInvariant(true, \"none\"); }")]
    [InlineData("var xs = ImmutableArray.Create((1, 2)); foreach ((W, int) p in xs) { Spec.LoopInvariant(true, \"none\"); }")]
    [InlineData("var xs = ImmutableArray.Create((1, 2)); foreach ((W a, int b) in xs) { Spec.LoopInvariant(true, \"none\"); }")]
    public async Task UnverifiedConversionOfAnElement_IsVer006AndRefused(string statements)
    {
        var diags = await Analyze($$"""
                public static int F()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: the conversion throws.");
                    {{statements}}
                    return 1;
                }
            """);
        Assert.True(Has(diags, "VER006"), Show(diags));
        Assert.True(Has(diags, "VER101"), Show(diags));
    }

    [Theory]
    [InlineData("(int, int) t = (x, 1); (P, int) u = t;")]
    [InlineData("(int, int) t = (x, 1); var u = ((P, int))t;")]
    [InlineData("(int, int) t = (x, 1); (P a, int b) = t;")]
    [InlineData("(int, (int, int)) t = (1, (x, 1)); (int a, (P b, int c)) = t;")]
    [InlineData("(int, int)? t = (x, 1); (P, int) u = t ?? (new P(1), 0);")]
    [InlineData("(int, int) t = (x, 1); (P, int)? u = t;")]
    public async Task VerifiedOperatorOfAnElement_ChecksItsPrecondition(string statements)
    {
        var refused = await Analyze($$"""
                public static int F(int x)
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: x may be 0.");
                    {{statements}}
                    return 1;
                }
            """);
        Assert.True(refused.Any(d => IsError(d) && string.Equals(d.Id, "VER102", StringComparison.Ordinal) &&
                                     d.GetMessage(CultureInfo.InvariantCulture).Contains("positive", StringComparison.Ordinal)), Show(refused));

        AssertProved(await Analyze($$"""
                public static int F(int x)
                {
                    Spec.Requires(x > 0, "positive");
                    Spec.Ensures<int>(r => r == 1, "The operator's precondition holds.");
                    {{statements}}
                    return 1;
                }
            """));
    }

    // A tuple comparison compares Q's elements as ints, converting each with Q's operator (review of #352).
    [Theory]
    [InlineData("(Q, int) a = (new Q(x), 1); var e = a == a;")]
    [InlineData("(Q, int) a = (new Q(x), 1); var e = a != (0, 1);")]
    [InlineData("(Q, int) a = (new Q(x), 1); var e = (0, 1) == a;")]
    [InlineData("(int, (Q, int)) a = (1, (new Q(x), 1)); var e = a == (1, (0, 1));")]
    public async Task VerifiedOperatorOfAnElementInAComparison_ChecksItsPrecondition(string statements) =>
        await VerifiedOperatorOfAnElement_ChecksItsPrecondition(statements);

    [Fact]
    public async Task VerifiedOperatorOfAnElement_GivesItsResult()
    {
        AssertProved(await Analyze("""
                public static int F(int x)
                {
                    Spec.Requires(x > 0, "positive");
                    Spec.Ensures<int>(r => r == x, "The operator keeps the number.");
                    (int, int) t = (x, 1);
                    (P, int) u = t;
                    (P a, int b) = t;
                    return u.Item1.V == a.V ? a.V : x;
                }
            """));
    }

    [Theory]
    [InlineData("checked")]
    [InlineData("unchecked")]
    public async Task NarrowingOfAnElement_IsChecked(string context)
    {
        var diags = await Analyze($$"""
                public static int F(int x)
                {
                    Spec.Ensures<int>(r => r == x, "Wrong: 300 does not fit in a byte.");
                    (int, int) t = (x, 1);
                    var u = {{context}}(((byte, int))t);
                    return u.Item1;
                }
            """);
        Assert.True(Has(diags, "VER102"), Show(diags));

        AssertProved(await Analyze($$"""
                public static int F(int x)
                {
                    Spec.Requires(x >= 0 && x <= 255, "fits");
                    Spec.Ensures<int>(r => r == x, "A value in range is kept.");
                    (int, int) t = (x, 1);
                    var u = {{context}}(((byte, int))t);
                    return u.Item1;
                }
            """));
    }

    [Fact]
    public async Task WideningOfAnElement_Proves()
    {
        AssertProved(await Analyze("""
                public static long F(int x)
                {
                    Spec.Ensures<long>(r => r == x, "A widening keeps the number.");
                    (int, int) t = (x, 1);
                    (long, long) u = t;
                    (long a, long b) = t;
                    return u.Item1 == a ? a : x;
                }
            """));
    }

    [Theory]
    [InlineData("public static int F(decimal x) { Spec.Ensures<int>(r => r == 0, \"Wrong: a big decimal does not fit.\"); (decimal, int) t = (x, 1); var u = ((int, int))t; return 0; }")]
    [InlineData("public static int F(double x) { Spec.Ensures<int>(r => r == 0, \"Wrong: NaN in a checked context throws.\"); (double, int) t = (x, 1); var u = checked(((int, int))t); return 0; }")]
    public async Task ConversionOfAnElementThatIsNotModelled_IsRefused(string member)
    {
        var diags = await Analyze(member);
        Assert.True(Has(diags, "VER101"), Show(diags));
    }

    [Fact]
    public async Task CycleThroughAConversionOfAnElement_NeedsAMeasure()
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync("""
            using Verifiable.Contracts;
            [Verifiable]
            public readonly record struct R(int V)
            {
                public static implicit operator R(int v) => new(Demo.Go());
            }
            [Verifiable]
            public static class Demo
            {
                public static int Go()
                {
                    Spec.Ensures<int>(r => r == 1, "Wrong: Go and the operator call each other forever.");
                    (int, int) t = (1, 2);
                    (R a, int b) = t;
                    return 1;
                }
            }
            """, [], buildProperties: null, extraGenerators: null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.Contains(diags, d => IsError(d) && string.Equals(d.Id, "VER101", StringComparison.Ordinal) &&
                                    d.GetMessage(CultureInfo.InvariantCulture).Contains("Decreases", StringComparison.Ordinal));
    }

    [Fact]
    public void ElementConversions_ListsTheCheckedFormInACheckedContext()
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("t",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                public readonly struct N
                {
                    public static explicit operator N(long v) => default;
                    public static explicit operator checked N(long v) => default;
                }
                """)],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var n = compilation.GetTypeByMetadataName("N")!;
        var longType = compilation.GetSpecialType(SpecialType.System_Int64);
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var from = compilation.CreateTupleTypeSymbol([longType, intType]);
        var to = compilation.CreateTupleTypeSymbol([n, intType]);
        var names = ExecutedCalls.ElementConversions(compilation, from, to).Select(m => m.Name).ToList();
        Assert.Equal(["op_Explicit", "op_CheckedExplicit"], names);
    }
}
