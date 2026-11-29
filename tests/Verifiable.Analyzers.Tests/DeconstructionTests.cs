using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>(a, b) = value</c> follows the <c>Deconstruct</c> the compiler chose (#131): a tuple's items, or a record's own
/// <c>Deconstruct</c> by parameter name. Any other one is refused, instead of read by field position or taken as unknown.
/// </summary>
public class DeconstructionTests
{
    private static async Task<Diagnostic[]> AnalyzeSmtOnly(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static string Program(string types, string body) => $$"""
        using System;
        using Verifiable.Contracts;
        namespace Sample;
        {{types}}
        [Verifiable]
        public static class X
        {
            {{body}}
        }
        """;

    [Fact]
    public async Task DerivedRecord_DeconstructsInParameterOrder()
    {
        // Derived(X, A, B) stores A and B (the base's) before X, but deconstructs as (X, A, B).
        var diags = await AnalyzeSmtOnly(Program(
            "public record Base(int A, int B); public sealed record Derived(int X, int A, int B) : Base(A, B);",
            """
            public static int First(Derived d)
            {
                Spec.Requires(d != null);
                Spec.Ensures<int>(r => r == d.X);
                var (x, a, b) = d;
                return x;
            }
            """));
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Fact]
    public async Task NullRecord_IsCheckedBeforeDeconstruction()
    {
        var diags = await AnalyzeSmtOnly(Program("public sealed record Duo(int A, int B);", """
            public static int First(Duo? p)
            {
                var (a, _) = p!;
                return a;
            }
            """));
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains("throws when the receiver is null")), Show(diags));
    }

    [Theory]
    [InlineData("", "var (y, m, d) = new DateOnly(2000, 1, 2); return y;", "DateOnly.Deconstruct")]
    [InlineData("public readonly record struct P(int A, int B); public static class PParts { public static void Deconstruct(this P p, out int b, out int a, out int z) { b = p.B; a = p.A; z = 0; } }",
        "var (b, a, z) = new P(1, 2); return b;", "PParts.Deconstruct")]
    [InlineData("public readonly record struct Q(int A, int B) { public void Deconstruct(out int b, out int a) { b = B; a = A; } }",
        "var (b, a) = new Q(1, 2); return b;", "Q.Deconstruct")]
    public async Task OtherDeconstruct_IsRefused(string types, string body, string shown)
    {
        var diags = await AnalyzeSmtOnly(Program(types, $$"""
            public static int M()
            {
                {{body}}
            }
            """));
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage().Contains($"calls '{shown}', which is not modelled")), Show(diags));
    }

    [Fact]
    public async Task NestedTuples_DeconstructInOrder()
    {
        var diags = await AnalyzeSmtOnly(Program("public readonly record struct P(int A, int B);", """
            public static int M(int x, int y, P p)
            {
                Spec.Requires(x >= -100 && x <= 100 && y >= -100 && y <= 100 && p.A >= -100 && p.A <= 100 && p.B >= -100 && p.B <= 100);
                Spec.Ensures<int>(r => r == x * 1000 + y * 100 + p.A * 10 + p.B);
                var ((a, b), (c, d)) = ((x, y), p);
                return a * 1000 + b * 100 + c * 10 + d;
            }
            """));
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Fact]
    public async Task RecordInheritingItsBaseDeconstruct_ReadsMembersByName()
    {
        // Sub declares no parameter list, so the compiler binds Base's Deconstruct; it reads Base's A and B by name.
        var diags = await AnalyzeSmtOnly(Program(
            "public record Base(int A, int B); public sealed record Sub : Base { public Sub(int a, int b) : base(a, b) { } public int Z { get; init; } }",
            """
            public static int Second(Sub s)
            {
                Spec.Requires(s != null);
                Spec.Ensures<int>(r => r == s.B);
                var (a, b) = s;
                return b;
            }
            """));
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Fact]
    public async Task RecordWithAnotherDeconstructOverload_StillDeconstructsWithTheCompilersOne()
    {
        var types = "public sealed record R(int A, int B) { public void Deconstruct(out int a) { a = A + 1; } }";
        var ok = await AnalyzeSmtOnly(Program(types, """
            public static int M(R r)
            {
                Spec.Requires(r != null);
                Spec.Ensures<int>(x => x == r.B);
                var (a, b) = r;
                return b;
            }
            """));
        Assert.True(ok.All(d => d.Severity != DiagnosticSeverity.Error), Show(ok));

        var sum = await AnalyzeSmtOnly(Program(types, """
            public static int M(R r)
            {
                Spec.Requires(r != null);
                var (a, b) = r;
                return a;
            }
            """));
        Assert.True(sum.All(d => d.Severity != DiagnosticSeverity.Error), Show(sum));
    }

    [Fact]
    public async Task NestedRecordDeconstruction_ReadsEachLevelByName()
    {
        var diags = await AnalyzeSmtOnly(Program(
            "public sealed record Inner(int A, int B); public sealed record Outer(int Z, Inner I);",
            """
            public static int M(Outer o)
            {
                Spec.Requires(o != null && o.I != null);
                Spec.Ensures<int>(r => r == o.I.B);
                var (z, (a, b)) = o;
                return b;
            }
            """));
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));
    }

    [Fact]
    public void Classify_DeconstructFollowsTheCompilersMethodUpTheRecordChain()
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("DeconstructProbe",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                namespace Sample;
                public record Base(int A, int B);
                public sealed record Sub : Base { public Sub(int a, int b) : base(a, b) { } }
                public sealed record Mixed(int A, int B) { public void Deconstruct(out int a) { a = A; } }
                public sealed record Own(int A, int B) { public void Deconstruct(out int b, out int a) { b = B; a = A; } }
                public sealed class Plain { public int A { get; init; } }
                """)],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var model = new StructuralModel(compilation, new SmtTypeSystem(useBitVec: false));
        INamedTypeSymbol Get(string name)
        {
            var t = compilation.GetTypeByMetadataName("Sample." + name)!;
            model.Types.GetSort(t);
            return t;
        }

        Assert.True(model.Classify(Get("Sub")).Deconstruct.IsModelled);
        Assert.True(model.Classify(Get("Mixed")).Deconstruct.IsModelled);
        Assert.Contains("which is not modelled", model.Classify(Get("Own")).Deconstruct.Reason);
        Assert.Contains("no instance Deconstruct", model.Classify(Get("Plain")).Deconstruct.Reason);
    }
}
