using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Query;

/// <summary>
/// What a contract's meaning depends on besides its own text: the values of source constants it names, the bodies of
/// the helpers it calls, and the rows of the value tables it looks up. The export writes these next to each contract
/// (<c>dependencies</c>), so <c>impact</c> can compare meaning instead of text: <c>Limits.MaxNights</c> going from 30 to 14
/// leaves the contract's text unchanged but narrows it.
/// </summary>
internal static class ContractDependencies
{
    private const int MaxDepth = 8;

    /// <summary>The dependencies of the guard and expression of one contract, sorted by kind and name; empty when there are none.</summary>
    public static List<object?> Build(SemanticModel model, params ExpressionSyntax?[] expressions)
    {
        var found = new SortedDictionary<string, ContractJsonObject>(StringComparer.Ordinal);
        foreach (var e in expressions)
        {
            if (e is not null) Collect(model, e, found, new HashSet<string>(StringComparer.Ordinal), 0);
        }
        return found.Values.Cast<object?>().ToList();
    }

    private static void Collect(SemanticModel model, SyntaxNode root, SortedDictionary<string, ContractJsonObject> found, HashSet<string> visiting, int depth)
    {
        foreach (var node in root.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case MemberAccessExpressionSyntax ma when model.GetSymbolInfo(ma.Expression).Symbol is INamedTypeSymbol type && ValueTableRows(type) is { } rows:
                {
                    var name = type.Name + "." + ma.Name.Identifier.ValueText;
                    // Only `For` (and `LastDayNumber`) depend on the rows; `FirstDayNumber` on the first start date.
                    var text = ma.Name.Identifier.ValueText == "FirstDayNumber" ? FirstStart(type) ?? rows : rows;
                    found["valueTable|" + name] = new ContractJsonObject().Add("kind", "valueTable").Add("name", name).Add("text", text);
                    break;
                }

                case IdentifierNameSyntax id:
                {
                    var symbol = model.GetSymbolInfo(id).Symbol;
                    if (symbol is IFieldSymbol { IsConst: true } field && field.ContainingType.TypeKind != TypeKind.Enum && IsSource(field))
                    {
                        var written = id.Parent is MemberAccessExpressionSyntax pm && pm.Name == id ? pm.ToString() : id.Identifier.ValueText;
                        found["constant|" + written] = new ContractJsonObject()
                            .Add("kind", "constant")
                            .Add("name", written)
                            .Add("type", field.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
                            .Add("value", Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture));
                    }
                    else if (symbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } method && IsSource(method) &&
                             method.ContainingType?.ToDisplayString() != "Verifiable.Contracts.Spec" && method.ContainingType is { } mt && ValueTableRows(mt) is null &&
                             id.Parent is InvocationExpressionSyntax or MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax })
                    {
                        AddHelper(model, method, found, visiting, depth);
                    }
                    break;
                }
            }
        }
    }

    private static void AddHelper(SemanticModel model, IMethodSymbol method, SortedDictionary<string, ContractJsonObject> found, HashSet<string> visiting, int depth)
    {
        var name = method.ContainingType.Name + "." + method.Name;
        var key = "helper|" + name + "/" + method.Parameters.Length.ToString(CultureInfo.InvariantCulture);
        if (found.ContainsKey(key) || depth >= MaxDepth || !visiting.Add(key)) return;

        var decl = method.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (decl is null) { visiting.Remove(key); return; }
        var helperModel = model.Compilation.GetSemanticModel(decl.SyntaxTree);
        var single = decl.ExpressionBody?.Expression ??
                     (decl.Body is { Statements: { Count: 1 } s } && s[0] is ReturnStatementSyntax r ? r.Expression : null);
        var node = new ContractJsonObject()
            .Add("kind", "helper")
            .Add("name", name)
            .Add("params", method.Parameters.Select(p => (object?)p.Name).ToList())
            .Add("text", ContractTreeBuilder.OneLine((decl.ExpressionBody?.ToString() ?? decl.Body?.ToString() ?? string.Empty)))
            .Add("body", single is null ? null : ContractTreeBuilder.Build(helperModel, single));
        found[key] = node;

        var nested = new SortedDictionary<string, ContractJsonObject>(StringComparer.Ordinal);
        Collect(helperModel, (SyntaxNode?)decl.ExpressionBody ?? (SyntaxNode?)decl.Body ?? decl, nested, visiting, depth + 1);
        node.Add("dependencies", nested.Values.Cast<object?>().ToList());
        visiting.Remove(key);
    }

    private static bool IsSource(ISymbol symbol) => symbol.Locations.Any(l => l.IsInSource);

    private static IEnumerable<AttributeData> TableAttributes(INamedTypeSymbol type) =>
        type.GetAttributes().Where(a => a.AttributeClass?.Name is "ValueTableAttribute");

    /// <summary>The text of all <c>[ValueTable]</c> rows of a type, or null when it has none.</summary>
    private static string? ValueTableRows(INamedTypeSymbol type)
    {
        var rows = TableAttributes(type).Select(Text).ToList();
        return rows.Count == 0 ? null : string.Join(" ", rows);
    }

    private static string? FirstStart(INamedTypeSymbol type) =>
        TableAttributes(type).FirstOrDefault()?.ConstructorArguments.FirstOrDefault().Value as string;

    private static string Text(AttributeData a) =>
        ContractTreeBuilder.OneLine(a.ApplicationSyntaxReference?.GetSyntax().ToString() ?? a.ToString() ?? string.Empty);
}
