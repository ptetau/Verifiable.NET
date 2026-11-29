using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #151: an iterator's postcondition is about the sequence it yields, which the prover does not build, so it is
/// refused instead of passing with nothing checked. The iterator's body is still checked.
/// </summary>
public class IteratorTests
{
    private static async Task<Diagnostic[]> Run(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer(), new VerifiableGatekeeperAnalyzer())).ToArray();

    [Theory]
    [InlineData("Spec.Ensures(false, \"Never ends.\");", "yield break;")]
    [InlineData("Spec.Ensures<IEnumerable<int>>(r => false, \"Never ends.\");", "yield break;")]
    [InlineData("Spec.Ensures<IEnumerable<int>>(r => true, \"Anything.\");", "yield return n;")]
    [InlineData("Spec.EnsuresWhen<IEnumerable<int>>(n > 2, r => false, \"Never ends.\");", "if (n > 5) yield break; yield return n;")]
    public async Task APostconditionOnAnIteratorIsRefused(string contract, string body)
    {
        var diags = await Run($$"""
            using System.Collections.Generic;
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static IEnumerable<int> Seq(int n)
                {
                    Spec.Requires(n >= 0 && n <= 10, "Small.");
                    {{contract}}
                    {{body}}
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER101" && d.GetMessage().Contains("iterator"));
    }

    [Fact]
    public async Task AnIteratorWithOnlyPreconditionsIsProved()
    {
        var diags = await Run("""
            using System.Collections.Generic;
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static IEnumerable<int> Seq(int n)
                {
                    Spec.Requires(n >= 1 && n <= 10, "Positive.");
                    yield return 100 / n;
                }
            }
            """);
        Assert.DoesNotContain(diags, d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task AnIteratorBodyIsStillChecked()
    {
        var diags = await Run("""
            using System.Collections.Generic;
            using Verifiable.Contracts;
            [Verifiable] public static class C
            {
                public static IEnumerable<int> Seq(int n)
                {
                    Spec.Requires(n >= 0 && n <= 10, "Small.");
                    yield return 100 / n;
                }
            }
            """);
        Assert.Contains(diags, d => d.Id == "VER102");
    }
}
