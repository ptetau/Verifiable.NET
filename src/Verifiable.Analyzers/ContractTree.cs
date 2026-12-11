using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Shared;

/// <summary>
/// A small ordered JSON model: strings, booleans, integers, <see langword="null"/>, <see cref="ContractJsonObject"/>
/// and <see cref="List{T}"/> of values. Keys keep the order they are added, so the output is stable.
/// </summary>
internal sealed class ContractJsonObject
{
    private readonly List<KeyValuePair<string, object?>> _items = new List<KeyValuePair<string, object?>>();

    public IReadOnlyList<KeyValuePair<string, object?>> Items => _items;

    public ContractJsonObject Add(string key, object? value)
    {
        _items.Add(new KeyValuePair<string, object?>(key, value));
        return this;
    }

    public object? Get(string key)
    {
        foreach (var kv in _items)
        {
            if (kv.Key == key)
            {
                return kv.Value;
            }
        }
        return null;
    }
}

/// <summary>Wraps a value so the writer prints it on one line even in indented output.</summary>
internal sealed class ContractJsonInline
{
    public ContractJsonInline(object? value) => Value = value;
    public object? Value { get; }
}

/// <summary>Writes the <see cref="ContractJsonObject"/> model as UTF-16 text: LF line breaks, no trailing spaces.</summary>
internal static class ContractJson
{
    public static string Write(object? value, bool indented)
    {
        var sb = new StringBuilder();
        WriteValue(sb, value, indented, 0);
        return sb.ToString();
    }

    private static void WriteValue(StringBuilder sb, object? value, bool indented, int depth)
    {
        switch (value)
        {
            case null:
                sb.Append("null");
                break;
            case string s:
                WriteString(sb, s);
                break;
            case bool b:
                sb.Append(b ? "true" : "false");
                break;
            case int i:
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                break;
            case ContractJsonInline inline:
                WriteValue(sb, inline.Value, false, depth);
                break;
            case ContractJsonObject o:
                if (o.Items.Count == 0)
                {
                    sb.Append("{}");
                    break;
                }
                sb.Append('{');
                for (var k = 0; k < o.Items.Count; k++)
                {
                    if (k > 0) sb.Append(',');
                    NewLine(sb, indented, depth + 1);
                    WriteString(sb, o.Items[k].Key);
                    sb.Append(indented ? ": " : ":");
                    WriteValue(sb, o.Items[k].Value, indented, depth + 1);
                }
                NewLine(sb, indented, depth);
                sb.Append('}');
                break;
            case List<object?> list:
                if (list.Count == 0)
                {
                    sb.Append("[]");
                    break;
                }
                sb.Append('[');
                for (var k = 0; k < list.Count; k++)
                {
                    if (k > 0) sb.Append(',');
                    NewLine(sb, indented, depth + 1);
                    WriteValue(sb, list[k], indented, depth + 1);
                }
                NewLine(sb, indented, depth);
                sb.Append(']');
                break;
            default:
                throw new InvalidOperationException("Unsupported JSON value: " + value.GetType().Name);
        }
    }

    private static void NewLine(StringBuilder sb, bool indented, int depth)
    {
        if (!indented) return;
        sb.Append('\n');
        sb.Append(' ', depth * 2);
    }

    private static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
    }
}

/// <summary>
/// Turns a contract expression (the condition of a <c>Spec.Requires</c>, a type's <c>IsValid</c> body, an invariant)
/// into the expression tree of the <c>verifiable-query/export@1</c> format: <c>{"op": ...}</c> nodes that each carry
/// the C# <c>type</c> of their value. Forms without a dedicated node become <c>{"op":"csharp","text":...}</c>, so nothing
/// is dropped silently. Property order is part of the format.
/// </summary>
/// <remarks>
/// This one file is compiled into Verifiable.Query (<c>verifiable-query export</c>) and Verifiable.Generators (the
/// <c>ExprTree</c> of the cross-assembly contract metadata), so the two cannot drift. Every op is described in
/// docs/manual.md and docs/schemas/export.v1.schema.json.
/// </remarks>
internal static class ContractTreeBuilder
{
    private const string SpecTypeName = "Verifiable.Contracts.Spec";

    private static readonly Dictionary<SyntaxKind, string> BinaryOps = new Dictionary<SyntaxKind, string>
    {
        [SyntaxKind.LogicalAndExpression] = "and",
        [SyntaxKind.LogicalOrExpression] = "or",
        [SyntaxKind.EqualsExpression] = "eq",
        [SyntaxKind.NotEqualsExpression] = "ne",
        [SyntaxKind.LessThanExpression] = "lt",
        [SyntaxKind.LessThanOrEqualExpression] = "le",
        [SyntaxKind.GreaterThanExpression] = "gt",
        [SyntaxKind.GreaterThanOrEqualExpression] = "ge",
        [SyntaxKind.AddExpression] = "add",
        [SyntaxKind.SubtractExpression] = "sub",
        [SyntaxKind.MultiplyExpression] = "mul",
        [SyntaxKind.DivideExpression] = "div",
        [SyntaxKind.ModuloExpression] = "mod",
        [SyntaxKind.BitwiseAndExpression] = "bitAnd",
        [SyntaxKind.BitwiseOrExpression] = "bitOr",
        [SyntaxKind.ExclusiveOrExpression] = "xor",
        [SyntaxKind.CoalesceExpression] = "coalesce",
    };

    /// <summary>The tree for <paramref name="e"/>, or <see langword="null"/> for a missing expression. <paramref name="resultParam"/> is the name the <c>Ensures</c> lambda gives the return value.</summary>
    public static ContractJsonObject? Build(SemanticModel model, ExpressionSyntax? e, string? resultParam = null)
    {
        // Parentheses and `!` carry no meaning in a tree.
        while (e is ParenthesizedExpressionSyntax || e is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
        {
            e = e is ParenthesizedExpressionSyntax p ? p.Expression : ((PostfixUnaryExpressionSyntax)e).Operand;
        }

        if (e is null)
        {
            return null;
        }

        // `x is { Length: >= 1 and <= 100 }` and friends become ordinary comparisons.
        if (e is IsPatternExpressionSyntax isp && CanWritePattern(isp.Pattern))
        {
            var operand = isp.Expression;
            return Pattern(isp.Pattern, () => Build(model, operand, resultParam), model.GetTypeInfo(operand).Type, model, resultParam);
        }

        var type = model.GetTypeInfo(e).Type;
        var typeName = type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        ContractJsonObject Node(string op) => new ContractJsonObject().Add("op", op).Add("type", typeName);

        switch (e)
        {
            case BinaryExpressionSyntax b when BinaryOps.TryGetValue(b.Kind(), out var op):
                return Node(op).Add("left", Build(model, b.Left, resultParam)).Add("right", Build(model, b.Right, resultParam));

            case PrefixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.LogicalNotExpression) || u.IsKind(SyntaxKind.UnaryMinusExpression):
                return Node(u.IsKind(SyntaxKind.LogicalNotExpression) ? "not" : "neg").Add("operand", Build(model, u.Operand, resultParam));

            case ConditionalExpressionSyntax c:
                return Node("cond")
                    .Add("test", Build(model, c.Condition, resultParam))
                    .Add("then", Build(model, c.WhenTrue, resultParam))
                    .Add("else", Build(model, c.WhenFalse, resultParam));

            case LiteralExpressionSyntax lit:
                return Node("const").Add("value", lit.IsKind(SyntaxKind.NullLiteralExpression) ? "null" : lit.Token.ValueText);

            case IdentifierNameSyntax id:
            {
                var sym = model.GetSymbolInfo(id).Symbol;
                var name = id.Identifier.ValueText;
                string op;
                if (name == resultParam) op = "result";
                else if (sym is IParameterSymbol) op = "param";
                else if (sym is ILocalSymbol) op = "local";
                else if (sym is IFieldSymbol || sym is IPropertySymbol) op = "member";
                else op = "name";
                return Node(op).Add("name", name);
            }

            case MemberAccessExpressionSyntax ma when model.GetSymbolInfo(ma.Expression).Symbol is INamedTypeSymbol:
                return Node("static").Add("name", ma.ToString());

            case MemberAccessExpressionSyntax ma:
                return Node("member").Add("name", ma.Name.Identifier.ValueText).Add("target", Build(model, ma.Expression, resultParam));

            case InvocationExpressionSyntax inv:
            {
                var m = model.GetSymbolInfo(inv).Symbol as IMethodSymbol;
                var isSpec = string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsName(m?.ContainingType), SpecTypeName, StringComparison.Ordinal);
                if (isSpec && (string.Equals(m!.Name, "ForAll", StringComparison.Ordinal) || string.Equals(m.Name, "Exists", StringComparison.Ordinal) || string.Equals(m.Name, "Sum", StringComparison.Ordinal)) && inv.ArgumentList.Arguments.Count == 3 &&
                    inv.ArgumentList.Arguments[2].Expression is SimpleLambdaExpressionSyntax { ExpressionBody: not null } q)
                {
                    return Node(m.Name == "ForAll" ? "forall" : m.Name == "Exists" ? "exists" : "sum")
                        .Add("variable", q.Parameter.Identifier.ValueText)
                        .Add("from", Build(model, inv.ArgumentList.Arguments[0].Expression, resultParam))
                        .Add("to", Build(model, inv.ArgumentList.Arguments[1].Expression, resultParam))
                        .Add("body", Build(model, q.ExpressionBody, resultParam));
                }

                if (isSpec && m!.Name == "Implies" && inv.ArgumentList.Arguments.Count == 2)
                {
                    return Node("implies")
                        .Add("left", Build(model, inv.ArgumentList.Arguments[0].Expression, resultParam))
                        .Add("right", Build(model, inv.ArgumentList.Arguments[1].Expression, resultParam));
                }

                var call = Node("call").Add("method", m is null ? inv.Expression.ToString() : m.ContainingType?.Name + "." + m.Name);
                call.Add("target", inv.Expression is MemberAccessExpressionSyntax callee && m is { IsStatic: false }
                    ? Build(model, callee.Expression, resultParam)
                    : null);
                var args = new List<object?>();
                foreach (var a in inv.ArgumentList.Arguments)
                {
                    args.Add(Build(model, a.Expression, resultParam));
                }
                return call.Add("args", args);
            }

            case SimpleLambdaExpressionSyntax { ExpressionBody: { } lambdaBody } lam:
                return Node("lambda")
                    .Add("variable", lam.Parameter.Identifier.ValueText)
                    .Add("body", Build(model, lambdaBody, resultParam));

            case ElementAccessExpressionSyntax ea when ea.ArgumentList.Arguments.Count == 1:
                return Node("index")
                    .Add("target", Build(model, ea.Expression, resultParam))
                    .Add("index", Build(model, ea.ArgumentList.Arguments[0].Expression, resultParam));

            case CastExpressionSyntax cast:
                return Node("cast").Add("operand", Build(model, cast.Expression, resultParam));

            case IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax nl } } isNull when nl.IsKind(SyntaxKind.NullLiteralExpression):
                return Node("isNull").Add("operand", Build(model, isNull.Expression, resultParam));

            case IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax nn } } } notNull when nn.IsKind(SyntaxKind.NullLiteralExpression):
                return Node("notNull").Add("operand", Build(model, notNull.Expression, resultParam));

            default:
                return Node("csharp").Add("text", OneLine(e.ToString()));
        }
    }

    /// <summary>An <c>implies</c> node (used by the metadata for the <c>When</c> contracts).</summary>
    public static ContractJsonObject Implies(ContractJsonObject? left, ContractJsonObject? right) =>
        new ContractJsonObject().Add("op", "implies").Add("type", "bool").Add("left", left).Add("right", right);

    /// <summary>The text of a node on one line.</summary>
    public static string OneLine(string text) =>
        string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));

    private static bool CanWritePattern(PatternSyntax p)
    {
        switch (p)
        {
            case ConstantPatternSyntax:
            case RelationalPatternSyntax:
                return true;
            case BinaryPatternSyntax b:
                return CanWritePattern(b.Left) && CanWritePattern(b.Right);
            case UnaryPatternSyntax u:
                return CanWritePattern(u.Pattern);
            case ParenthesizedPatternSyntax pp:
                return CanWritePattern(pp.Pattern);
            case RecursivePatternSyntax r:
                return r.Type is null && r.Designation is null && r.PositionalPatternClause is null &&
                    (r.PropertyPatternClause?.Subpatterns.All(sp => sp.NameColon is not null && CanWritePattern(sp.Pattern)) ?? true);
            default:
                return false;
        }
    }

    private static ContractJsonObject BoolNode(string op) => new ContractJsonObject().Add("op", op).Add("type", "bool");

    /// <summary>A pattern applied to an operand (built by <paramref name="operand"/>) as a predicate.</summary>
    private static ContractJsonObject? Pattern(PatternSyntax p, Func<ContractJsonObject?> operand, ITypeSymbol? operandType, SemanticModel model, string? resultParam)
    {
        ContractJsonObject Binary(string op, ContractJsonObject? left, ContractJsonObject? right) =>
            BoolNode(op).Add("left", left).Add("right", right);

        switch (p)
        {
            case ParenthesizedPatternSyntax pp:
                return Pattern(pp.Pattern, operand, operandType, model, resultParam);
            case ConstantPatternSyntax c when c.Expression is LiteralExpressionSyntax nl && nl.IsKind(SyntaxKind.NullLiteralExpression):
                return BoolNode("isNull").Add("operand", operand());
            case ConstantPatternSyntax c:
                return Binary("eq", operand(), Build(model, c.Expression, resultParam));
            case RelationalPatternSyntax r:
            {
                string op;
                switch (r.OperatorToken.Kind())
                {
                    case SyntaxKind.LessThanToken: op = "lt"; break;
                    case SyntaxKind.LessThanEqualsToken: op = "le"; break;
                    case SyntaxKind.GreaterThanToken: op = "gt"; break;
                    default: op = "ge"; break;
                }
                return Binary(op, operand(), Build(model, r.Expression, resultParam));
            }
            case BinaryPatternSyntax b:
                return Binary(
                    b.OperatorToken.IsKind(SyntaxKind.AndKeyword) ? "and" : "or",
                    Pattern(b.Left, operand, operandType, model, resultParam),
                    Pattern(b.Right, operand, operandType, model, resultParam));
            case UnaryPatternSyntax u:
                return BoolNode("not").Add("operand", Pattern(u.Pattern, operand, operandType, model, resultParam));
            case RecursivePatternSyntax rec:
            {
                // `{ A: p, B: q }` on a reference type means: not null, and A matches p, and B matches q.
                var parts = new List<Func<ContractJsonObject?>>();
                if (operandType is { IsReferenceType: true })
                {
                    parts.Add(() => BoolNode("notNull").Add("operand", operand()));
                }

                if (rec.PropertyPatternClause is not null)
                {
                    foreach (var sub in rec.PropertyPatternClause.Subpatterns)
                    {
                        var name = sub.NameColon!.Name.Identifier.ValueText;
                        var memberType = operandType?.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault()?.Type
                                         ?? operandType?.GetMembers(name).OfType<IFieldSymbol>().FirstOrDefault()?.Type;
                        ContractJsonObject? Member() =>
                            new ContractJsonObject()
                                .Add("op", "member")
                                .Add("type", memberType?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
                                .Add("name", name)
                                .Add("target", operand());
                        var subPattern = sub.Pattern;
                        parts.Add(() => Pattern(subPattern, Member, memberType, model, resultParam));
                    }
                }

                if (parts.Count == 0)
                {
                    return BoolNode("const").Add("value", "true");
                }

                ContractJsonObject? Chain(int i) =>
                    i == parts.Count - 1 ? parts[i]() : Binary("and", parts[i](), Chain(i + 1));
                return Chain(0);
            }
        }
        return null;
    }
}
