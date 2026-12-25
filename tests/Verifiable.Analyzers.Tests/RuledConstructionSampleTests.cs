using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #366, ahead of S4: a copy of a sample with each ruled record written in the new form (an explicit constructor that ends
/// with <c>VerifiableEntry.Built(this)</c>) and each <c>with</c> on one written as a constructor call, proved with no
/// contract added. The samples themselves are not changed.
/// </summary>
public class RuledConstructionSampleTests
{
    private const string Ledger = "AccountingApp/AccountingApp.Shared/";

    /// <summary>How a <c>with</c> that changes only a balance is written.</summary>
    public enum Balance
    {
        Constructor,
        HelperWithNoContract,
        HelperWithContracts,
    }

    [Theory]
    [InlineData(Ledger + "DomainTypes.cs", Ledger + "LedgerEngine.cs", Balance.Constructor)]
    [InlineData(Ledger + "DomainTypes.cs", Ledger + "LedgerEngine.cs", Balance.HelperWithContracts)]
    [InlineData(Ledger + "DomainTypes.cs", Ledger + "LedgerEngine.cs", Balance.HelperWithNoContract)]
    [InlineData("InventoryPricing/DomainTypes.cs", "InventoryPricing/PricingEngine.cs", Balance.Constructor)]
    public async Task ASampleInTheNewForm_IsProved_ButForAHelperWithNoContract(string types, string engine, Balance balance)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Verifiable.NET.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("No Verifiable.NET.sln above the tests.");
        }

        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        const string Usings = "global using System; global using System.Collections.Generic; global using System.Linq;";
        var trees = new[] { types, engine }
            .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root.FullName, "samples", file)), parse, path: Path.GetFileName(file)))
            .Append(CSharpSyntaxTree.ParseText(Usings, parse, path: "Usings.cs"))
            .ToList();

        var ruled = trees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<RecordDeclarationSyntax>())
            .Where(r => r.ParameterList is not null && r.Members.Any(m => m.AttributeLists.ToString().Contains("[Invariant", StringComparison.Ordinal)))
            .ToDictionary(r => r.Identifier.Text, r => r.ParameterList!.Parameters.Select(p => (Type: p.Type!.ToString(), Name: p.Identifier.Text)).ToList(), StringComparer.Ordinal);
        var rewritten = trees.Select(t => CSharpSyntaxTree.ParseText(Rewrite(t, trees, ruled, balance, parse), parse, path: t.FilePath)).ToList();

        var compilation = CSharpCompilation.Create(
            "Sample", rewritten, AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse, optionsProvider: AnalyzerTestHarness.GeneratorOptions());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        var diagnostics = await updated.WithAnalyzers(
            [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer(), new EntryGuardAnalyzer()],
            new AnalyzerOptions([], AnalyzerTestHarness.GeneratorOptions(AnalyzerTestHarness.CheckedBuild))).GetAllDiagnosticsAsync();

        Assert.NotEmpty(ruled);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Id + " " + d.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Split('\n')[0]).ToList();
        if (balance != Balance.HelperWithNoContract)
        {
            Assert.Equal([], errors);
            return;
        }

        // The helper fails (nothing says its argument keeps the rule `new` must show), and its callers lose its fields.
        Assert.Contains(errors, e => e.Contains("of Account.WithBalance fails", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("of LedgerEngine.PostCheckedAssetTransfer fails", StringComparison.Ordinal));
    }

    /// <summary>The file with its ruled records and the <c>with</c> expressions on them in the new form.</summary>
    private static string Rewrite(SyntaxTree tree, List<SyntaxTree> all, Dictionary<string, List<(string Type, string Name)>> ruled, Balance balance, CSharpParseOptions parse)
    {
        var compilation = CSharpCompilation.Create("Original", all, AnalyzerTestHarness.CollectDefaultReferences(extraReferences: null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(AnalyzerTestHarness.CreateDefaultGenerators(extraGenerators: null), parseOptions: parse);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        var model = updated.GetSemanticModel(tree);
        var root = tree.GetRoot();
        var targets = root.DescendantNodes().Where(n => n switch
        {
            RecordDeclarationSyntax r => ruled.ContainsKey(r.Identifier.Text),
            WithExpressionSyntax w => model.GetTypeInfo(w).Type is { } type && ruled.ContainsKey(type.Name),
            _ => false,
        });
        return root.ReplaceNodes(targets, (original, node) => node switch
        {
            RecordDeclarationSyntax record => (SyntaxNode)Declaration(record, ruled[record.Identifier.Text], balance),
            WithExpressionSyntax with => Construction(with, model.GetTypeInfo((WithExpressionSyntax)original).Type!.Name, ruled, balance),
            _ => node,
        }).ToFullString();
    }

    private static MemberDeclarationSyntax Declaration(RecordDeclarationSyntax record, List<(string Type, string Name)> parts, Balance balance)
    {
        var name = record.Identifier.Text;
        var created = $"new({string.Join(", ", parts.Select(p => IsBalance(p.Name) ? "b" : "a." + p.Name))})";
        var ensures = string.Join(" && ", parts.Select(p => $"r.{p.Name} == {(IsBalance(p.Name) ? "b" : "a." + p.Name)}"));
        var withBalance = parts.Any(p => IsBalance(p.Name)) ? Helper(name, balance, created, ensures) : "";
        return SyntaxFactory.ParseMemberDeclaration($$"""
            {{record.AttributeLists.ToFullString()}}{{record.Modifiers.ToString().Replace("record", "", StringComparison.Ordinal)}} partial record struct {{name}}
            {
                public {{name}}({{string.Join(", ", parts.Select(p => p.Type + " " + p.Name))}})
                {
                    {{string.Concat(parts.Select(p => $"this.{p.Name} = {p.Name}; "))}}
                    VerifiableEntry.Built(this);
                }
                {{string.Concat(parts.Select(p => $"public {p.Type} {p.Name} {{ get; }} "))}}
                {{withBalance}}
                {{record.Members.ToFullString()}}
            }
            """)!;
    }

    private static bool IsBalance(string part) => string.Equals(part, "Balance", StringComparison.Ordinal);

    private static string Helper(string name, Balance balance, string created, string ensures) => balance switch
    {
        Balance.HelperWithNoContract => $"public static {name} WithBalance({name} a, decimal b) => {created};",
        Balance.HelperWithContracts => $"public static {name} WithBalance({name} a, decimal b) {{ Spec.Requires(b >= -Limits.Balance && b <= Limits.Balance); Spec.Ensures<{name}>(r => {ensures}); return {created}; }}",
        _ => "",
    };

    private static ExpressionSyntax Construction(WithExpressionSyntax with, string name, Dictionary<string, List<(string Type, string Name)>> ruled, Balance balance)
    {
        var set = with.Initializer.Expressions.OfType<AssignmentExpressionSyntax>().ToDictionary(a => a.Left.ToString(), a => a.Right.ToString(), StringComparer.Ordinal);
        var source = with.Expression.ToString();
        var call = balance != Balance.Constructor && set.Keys.SequenceEqual(["Balance"], StringComparer.Ordinal)
            ? $"{name}.WithBalance({source}, {set["Balance"]})"
            : $"new {name}({string.Join(", ", ruled[name].Select(p => set.TryGetValue(p.Name, out var value) ? value : source + "." + p.Name))})";
        return SyntaxFactory.ParseExpression(call).WithTriviaFrom(with);
    }
}
