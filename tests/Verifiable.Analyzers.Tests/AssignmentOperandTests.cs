using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #330: each operand of an assignment target (the receiver and the index arguments) is evaluated once, in C#'s order,
/// and the read and the write use the same value. Each method states in its postcondition what the compiled program
/// returns: <see cref="CompiledProgram_ReturnsTheStatedValues"/> runs it, and the other test proves it. Before, the
/// index of <c>this[n++]++</c> was lowered twice, so the model added 2 to <c>n</c>.
/// </summary>
public class AssignmentOperandTests
{
    private static readonly (string Name, int Returns, string Body)[] Cases =
    [
        ("Postfix", 1, "var c = new Row(); int n = 0; c[n++]++; return n;"),
        ("Prefix", 1, "var c = new Row(); int n = 0; ++c[++n]; return n;"),
        ("Decrement", -1, "var c = new Row(); int n = 0; c[n--]--; --c[n]; return n;"),
        ("Compound", 1, "var c = new Row(); int n = 0; c[n++] += 2; return n;"),
        ("CompoundValueAfter", 11, "var c = new Row(); int n = 0; int m = 0; c[n++] += (m = n * 10); return n + m;"),
        ("Simple", 11, "var c = new Row(); int n = 0; int m = 0; c[n++] = (m = n * 10); return n + m;"),
        ("IndexBeforeValue", 1, "var c = new Row(); int n = 0; int m = (c[n] = ++n); return m;"),
        ("NamedOutOfOrder", 22001, "var c = new Grid2(); int n = 1; int m = (c[j: n++, i: n * 10] += 0); return n * 10000 + m;"),
        ("InitializerOrder", 1, "int n = 0; _ = new Row { [n++] = n }; return n;"),
        ("Nested", 1, "var c = new Boxes(); int n = 0; c[n++].X++; return n;"),
        ("Deconstruction", 112, "var c = new Row(); int n = 0; int a = 0; (c[n++], c[n++]) = (a = n * 56, 0); return a + (n * 0);"),
    ];

    private const string Types = """
        [Verifiable] public sealed record Row { public int this[int k] { get => 0; set { } } }
        [Verifiable] public sealed record Names { public string? this[int k] { get => null; set { } } }
        [Verifiable] public sealed record Grid2
        {
            public int this[int i, int j] { get { Spec.Requires(i >= 0 && i < 100 && j >= 0 && j < 100, "s"); Spec.Ensures<int>(r => r == i * 100 + j, "x"); return i * 100 + j; } set { } }
        }
        [Verifiable] public sealed record Box { public int X { get; set; } }
        [Verifiable] public sealed record Boxes { public Box this[int k] { get => new Box(); set { } } }
        """;

    private static string Source() => $$"""
        #nullable enable
        using Verifiable.Contracts;
        {{Types}}
        [Verifiable] public static class App
        {
        {{string.Join('\n', Cases.Select(c => string.Create(CultureInfo.InvariantCulture,
            $"public static int {c.Name}() {{ Spec.Ensures<int>(r => r == {c.Returns}, \"x\"); {c.Body} }}")))}}
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> Analyze(string source, params DiagnosticAnalyzer[] analyzers) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync(source, extraReferences: null, buildProperties: null, extraGenerators: null, analyzers);

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    [Fact]
    public void CompiledProgram_ReturnsTheStatedValues()
    {
        using var image = new MemoryStream();
        var emitted = AnalyzerTestHarness.LibraryCompilation(Source(), "Operands", buildProperties: null, generators: [], extraReferences: null).Emit(image);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext("operands-" + Guid.NewGuid().ToString("N"), isCollectible: true);
        var app = context.LoadFromStream(image).GetType("App")!;
        var wrong = new List<string>();
        foreach (var (name, returns, _) in Cases)
        {
            var ran = app.GetMethod(name)!.Invoke(obj: null, parameters: null);
            if (!returns.Equals(ran))
            {
                wrong.Add($"{name} returned {ran}");
            }
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public async Task OperandsOfATarget_AreEvaluatedOnce()
    {
        // The prover alone: the gatekeeper refuses a settable member (VER001), and the question here is what the prover computes.
        var diags = await Analyze(Source(), new VerifiableSmtAnalyzer());
        Assert.True(!diags.Any(d => d.Severity == DiagnosticSeverity.Error), Show(diags));
    }

    /// <summary><c>??=</c> on an indexer is refused, with or without a side effect in the index: the prover does not check its write.</summary>
    [Fact]
    public async Task CoalesceAssignmentToAnIndexer_IsRefused()
    {
        var diags = await Analyze($$"""
            #nullable enable
            using Verifiable.Contracts;
            {{Types}}
            [Verifiable] public static class App
            {
                public static void Plain() { var c = new Names(); c[0] ??= "a"; }
                public static void Counted() { var c = new Names(); int n = 0; c[n++] ??= "a"; }
            }
            """, new VerifiableSmtAnalyzer());
        foreach (var method in new[] { "App.Plain", "App.Counted" })
        {
            Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains(method, StringComparison.Ordinal)), Show(diags));
        }
    }

    /// <summary>An object initializer evaluates the index before the value.</summary>
    [Fact]
    public async Task ObjectInitializerAndTheThrowingProgram()
    {
        var diags = await Analyze("""
            using Verifiable.Contracts;
            [Verifiable] public sealed record C
            {
                public int this[int k] { get => 0; init { Spec.Decreases(value, "d"); if (value == 7 && k == 0) { int n = k; this[n++]++; _ = 100 / (n - 1); } } }
            }
            [Verifiable] public static class App { public static int Use() { _ = new C { [0] = 7 }; return 0; } }
            """, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage(CultureInfo.InvariantCulture).Contains("DivisionByZero", StringComparison.Ordinal)), Show(diags));
    }
}
