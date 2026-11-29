using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A left-nested <c>??</c> chain used to repeat its left operand twice per level, so the formula doubled at every
/// level and 12 levels needed gigabytes (found by translation validation). The cause was the path condition at each join,
/// which repeated the conditions of both incoming edges. The lowerer now names it, and the other terms it uses twice.
/// </summary>
public class NullableCoalesceSharingTests
{
    private const int Levels = 16;

    private static string Chain(int levels)
    {
        var e = "n";
        for (var i = 0; i < levels; i++)
        {
            e = i % 2 == 0 ? $"({e} ?? m)" : $"({e} ?? (int?)(x + {i}))";
        }

        return e;
    }

    [Fact]
    public async Task DeepLeftNestedCoalesce_IsLinear()
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public static class D {
                public static int Proved(int x, int? n, int? m)
                {
                    Spec.Requires(n == 6 && m == 1 && x == 0, "pinned");
                    Spec.Ensures<int>(r => r == 6, "n wins");
                    return {{Chain(Levels)}} ?? 0;
                }
                public static int Refuted(int x, int? n, int? m)
                {
                    Spec.Requires(n == null && m == 7 && x == 0, "pinned");
                    Spec.Ensures<int>(r => r == 6, "m wins, not 6");
                    return {{Chain(Levels)}} ?? 0;
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer());

        Assert.DoesNotContain(diags, d => d.Id is "VER101" or "VER103" or "AD0001");
        var refuted = diags.Where(d => d.Id == "VER102").ToList();
        Assert.Single(refuted);
        Assert.Contains("Refuted", refuted[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The script grows linearly with the chain: doubling the levels about doubles it. Before the fix each level doubled the
    /// script, so 10 levels were 32 times the size of 5. This checks the size the lowerer writes, not how long the solver
    /// takes, which depends on how busy the machine is.
    /// </summary>
    [Fact]
    public void DeepLeftNestedCoalesce_ScriptGrowsLinearly()
    {
        var small = ScriptSize(5);
        var large = ScriptSize(10);
        Assert.True(large < small * 4, $"5 levels: {small} characters; 10 levels: {large} characters");
    }

    private static long ScriptSize(int levels)
    {
        var source = $$"""
            using Verifiable.Contracts;
            [Verifiable] public static class D {
                public static int M(int x, int? n, int? m)
                {
                    Spec.Ensures<int>(r => r == 6, "goal");
                    return {{Chain(levels)}} ?? 0;
                }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            "Sharing",
            new[] { tree },
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var model = compilation.GetSemanticModel(tree);
        var syntax = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var method = model.GetDeclaredSymbol(syntax)!;
        var block = (IMethodBodyOperation)model.GetOperation(syntax)!;
        var outcome = new CfgSsaLowerer(compilation, method).Lower(ControlFlowGraph.Create(block), ImmutableArray.Create<IOperation>(block));
        Assert.Empty(outcome.Errors);
        Assert.NotEmpty(outcome.Obligations);
        return outcome.Obligations.Sum(o => (long)o.ScriptPreamble.Length + o.PathCondition.Length + o.GoalTerm.Length);
    }
}
