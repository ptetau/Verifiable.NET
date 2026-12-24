using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #330: an indexer with a by-reference parameter is passed the variable, so C# reads its value when the accessor runs,
/// after the right-hand side. The model holds the value the variable had before, so such a target is refused: each of
/// these was proved, and reads another index than the program does.
/// </summary>
public class ByReferenceIndexerTargetTests
{
    [Theory]
    [InlineData("in int", "int z; (this[in n], z) = (n = k, 0);")]
    [InlineData("in int", "int z; (this[n], z) = (n = k, 0);")]
    [InlineData("ref readonly int", "int z; (this[in n], z) = (n = k, 0);")]
    [InlineData("in int", "this[in n] = (n = k);")]
    [InlineData("in int", "this[n] = 0;")]
    [InlineData("in int", "this[in n] += (n = k);")]
    [InlineData("in int", "this[in n]++;")]
    [InlineData("in int", "this[n]++;")]
    [InlineData("in int", "_ = new C { [in n] = (n = k) };")]
    [InlineData("in int", "_ = new C { [n] = 0 };")]
    public async Task ATarget_IsRefused(string parameter, string statement)
    {
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using Verifiable.Contracts;
            [Verifiable] public sealed record C
            {
                public int this[{{parameter}} i] { get => 0; init { } }
                public int Go { get => 0; init { int k = value; int n = 0; {{statement}} } }
            }
            """, extraReferences: null, buildProperties: null, extraGenerators: null, new VerifiableSmtAnalyzer());

        Assert.True(
            diags.Any(d => d.Id == "VER101" && d.GetMessage(CultureInfo.InvariantCulture).Contains("by-reference parameter", StringComparison.Ordinal)),
            string.Join('\n', diags.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString())));
    }
}
