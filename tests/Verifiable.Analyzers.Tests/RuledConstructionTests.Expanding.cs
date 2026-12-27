using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>#366: the walk over what a ruled type holds ends on a type that holds an ever larger type of itself.</summary>
public partial class RuledConstructionTests
{
    private const string Expanding = """
        #nullable enable
        using Verifiable.Contracts;
        public sealed record Box<T> { public T? Item { get; } }
        public sealed record Nest<T> { public Nest<Box<T>>? Next { get; } public int N { get; } }
        public readonly record struct Pair<TLeft, TRight>(TLeft Left, TRight Right);
        public sealed record Twice<T> { public Twice<Pair<T, T>>? Next { get; } public int N { get; } }
        public sealed record Fork<T> { public Fork<Box<T>>? Left { get; } public Fork<Pair<T, int>>? Right { get; } public int N { get; } }
        [Verifiable] public sealed partial record Holder
        {
            public Holder(PART<int> part) { Part = part; VerifiableEntry.Built(this); }
            public PART<int> Part { get; }
            [Invariant("Not zero.")] public bool Present() => Part.N == 0;
        }
        """;

    // Only the analyzer of the shape runs: the prover walks the same types with no bound of its own.
    [Theory]
    [InlineData("Nest")]
    [InlineData("Twice")]
    [InlineData("Fork")]
    public async Task ATypeThatGrowsAtEachStep_IsRefusedByTheShape(string part)
    {
        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText(Expanding.Replace("PART", part, StringComparison.Ordinal), new CSharpParseOptions(LanguageVersion.Preview), path: "App.cs")],
            AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var reported = await compilation.WithAnalyzers([new RuledFormAnalyzer()]).GetAnalyzerDiagnosticsAsync();

        var message = Assert.Single(reported, d => string.Equals(d.Id, "VER010", StringComparison.Ordinal)).GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("holds more than can be read through", message, StringComparison.Ordinal);
    }
}
