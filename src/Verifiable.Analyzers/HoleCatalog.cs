using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Everything about <c>Spec.Hole</c>: spotting a hole, and writing the work-list record for it. The VER408 analyzer, the
/// proof analyzer (which skips a method with a hole) and <c>verifiable-query holes</c> all use it, so they agree.
/// </summary>
internal static class HoleCatalog
{
    private static readonly SymbolDisplayFormat SignatureFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility | SymbolDisplayMemberOptions.IncludeModifiers |
                       SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName |
                          SymbolDisplayParameterOptions.IncludeDefaultValue,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                              SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers |
                              SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>True if <paramref name="method"/> is <c>Spec.Hole</c>, either form.</summary>
    public static bool IsHole(IMethodSymbol method) => VerifiableSymbolHelpers.IsSpecCall(method, "Hole");

    /// <summary>True if any operation under <paramref name="blocks"/> calls <c>Spec.Hole</c>.</summary>
    public static bool ContainsHole(IEnumerable<IOperation> blocks)
    {
        var stack = new Stack<IOperation>(blocks);
        while (stack.Count > 0)
        {
            var op = stack.Pop();
            if (op is IInvocationOperation inv && IsHole(inv.TargetMethod))
            {
                return true;
            }
            foreach (var child in op.ChildOperations)
            {
                stack.Push(child);
            }
        }
        return false;
    }

    /// <summary>True if the source of <paramref name="method"/> calls <c>Spec.Hole</c> (found by name, then confirmed by symbol).</summary>
    public static bool MethodHasHole(Compilation compilation, IMethodSymbol method)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            var node = reference.GetSyntax();
            SemanticModel? model = null;
            foreach (var call in node.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var name = call.Expression switch
                {
                    MemberAccessExpressionSyntax { Name: { } n } => n.Identifier.ValueText,
                    IdentifierNameSyntax id => id.Identifier.ValueText,
                    _ => null,
                };
                if (name != "Hole")
                {
                    continue;
                }

                model ??= compilation.GetSemanticModel(reference.SyntaxTree);
                if (model.GetSymbolInfo(call).Symbol is IMethodSymbol m && IsHole(m))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>The holes in <paramref name="constructs"/>, in a stable order.</summary>
    public static List<ClauseConstruct> Holes(IEnumerable<ClauseConstruct> constructs) =>
        constructs.Where(c => c.Kind == "hole")
            .Select(c => (Construct: c, Pos: c.Location.GetLineSpan()))
            .OrderBy(x => x.Pos.Path, StringComparer.Ordinal)
            .ThenBy(x => x.Pos.StartLinePosition.Line)
            .ThenBy(x => x.Pos.StartLinePosition.Character)
            .Select(x => x.Construct)
            .ToList();

    /// <summary>The headline of the VER408 message.</summary>
    public static string Headline(ClauseConstruct hole, string? clauseText)
    {
        var kind = hole.Symbol is IMethodSymbol ? "method" : "member";
        var text = $"HOLE: {kind} `{hole.SymbolDisplay}` has an unfilled body";
        if (hole.Clause is not null)
        {
            text += $" for clause {hole.Clause}";
            if (!string.IsNullOrWhiteSpace(clauseText))
            {
                text += ": " + OneLine(clauseText!);
            }
        }
        return text + ". Write the body in place of Spec.Hole; the build fails until then.";
    }

    /// <summary>
    /// The single-line JSON record for one hole: <c>symbol</c> (documentation ID), <c>signature</c>, <c>file</c>, <c>line</c>,
    /// <c>clause</c>, <c>clauseText</c> and <c>contracts</c> (the method's leading contract calls, with their reasons).
    /// </summary>
    public static string Record(Compilation compilation, ClauseConstruct hole, string? clauseText, string file)
    {
        var span = hole.Location.GetLineSpan();
        var sb = new StringBuilder();
        sb.Append("{\"rule\":\"VER408\"");
        AppendString(sb, "symbol", hole.Symbol.GetDocumentationCommentId());
        AppendString(sb, "signature", Signature(hole.Symbol));
        AppendString(sb, "file", file);
        sb.Append(",\"line\":").Append(span.StartLinePosition.Line + 1);
        AppendString(sb, "clause", hole.Clause);
        AppendString(sb, "clauseText", clauseText);
        sb.Append(",\"contracts\":[");
        var first = true;
        foreach (var c in Contracts(compilation, hole))
        {
            if (!first)
            {
                sb.Append(',');
            }
            first = false;
            sb.Append("{\"kind\":").Append(Quote(c.Kind));
            AppendString(sb, "text", c.Text);
            AppendString(sb, "because", c.Because);
            AppendString(sb, "clause", c.Clause);
            sb.Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    private static string? Signature(ISymbol symbol) =>
        symbol is IMethodSymbol m ? OneLine(m.ToDisplayString(SignatureFormat)) : OneLine(symbol.ToDisplayString());

    private static IEnumerable<(string Kind, string Text, string? Because, string? Clause)> Contracts(Compilation compilation, ClauseConstruct hole)
    {
        var tree = hole.Location.SourceTree;
        if (tree is null || hole.Symbol.DeclaringSyntaxReferences.IsDefaultOrEmpty)
        {
            yield break;
        }

        var member = hole.Symbol.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax())
            .FirstOrDefault(n => n.SyntaxTree == tree) ?? hole.Symbol.DeclaringSyntaxReferences[0].GetSyntax();
        var model = compilation.GetSemanticModel(member.SyntaxTree);

        bool IsSpec(InvocationExpressionSyntax call) =>
            model.GetSymbolInfo(call).Symbol is IMethodSymbol m && VerifiableSymbolHelpers.IsSpecCall(m, m.Name);

        foreach (var call in LeadingContractBlock.GetLeadingSpecCalls(member, IsSpec))
        {
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol m || IsHole(m))
            {
                continue;
            }

            yield return (
                m.Name,
                OneLine(call.ToString()),
                ConstantString(model, SpecCallArguments.Get(call, m.Name, SpecCallArguments.BecauseOrdinal(m.Name))),
                ConstantString(model, SpecCallArguments.Get(call, m.Name, SpecCallArguments.ClauseOrdinal(m.Name))) is { } id && id != ClauseManifest.Technical ? id : null);
        }
    }

    private static string? ConstantString(SemanticModel model, ExpressionSyntax? expr) =>
        expr is not null && model.GetConstantValue(expr) is { HasValue: true, Value: string s } ? s : null;

    /// <summary>Collapses whitespace runs, including newlines, to single spaces.</summary>
    public static string OneLine(string text)
    {
        var sb = new StringBuilder(text.Length);
        var space = false;
        foreach (var ch in text.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                space = true;
                continue;
            }
            if (space)
            {
                sb.Append(' ');
                space = false;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static void AppendString(StringBuilder sb, string name, string? value) =>
        sb.Append(',').Append(Quote(name)).Append(':').Append(value is null ? "null" : Quote(value));

    /// <summary>A JSON string literal for <paramref name="value"/>.</summary>
    public static string Quote(string value)
    {
        var sb = new StringBuilder(value.Length + 2).Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < ' ')
                    {
                        sb.Append("\\u").Append(((int)ch).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
