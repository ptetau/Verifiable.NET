using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Verifiable.CodeFixes;

/// <summary>
/// Adds <c>Spec.Requires(...)</c> bounds on the parameters of an <c>int</c> or <c>long</c> sum, difference or product
/// that the prover found can overflow (fixes the <c>VER102</c> <c>Overflow</c> obligation).
/// </summary>
/// <remarks>
/// <para>
/// It handles <c>a + b</c>, <c>a - b</c> and <c>a * b</c> where each operand is a parameter of the method that is never
/// assigned in the method, or an integer literal. The bounds are plain constants chosen so the result always fits (for
/// <c>int</c>, <c>-1000000000..1000000000</c> for a sum and <c>-46340..46340</c> for a product); they go at the end of the
/// method's leading <c>Spec.Requires</c> block.
/// </para>
/// <para>
/// The fix only narrows what callers may pass. The analyzer re-checks the method, and checks every caller against the new
/// precondition, so it cannot make anything unsound. It never adds <c>[UncheckedArithmetic]</c>, <c>unchecked</c>, or a
/// pragma, and it declines a more complicated expression rather than guess.
/// </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddOverflowPreconditionCodeFixProvider)), Shared]
public sealed class AddOverflowPreconditionCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["VER102"];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => null!;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];
        if (!diagnostic.Properties.TryGetValue("ObligationKind", out var kind) || kind != "Overflow")
        {
            return;
        }

        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null || model is null) return;

        var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
        var expr = node.AncestorsAndSelf().OfType<BinaryExpressionSyntax>().FirstOrDefault(b => b.Span == diagnostic.Location.SourceSpan)
                   ?? node.AncestorsAndSelf().OfType<BinaryExpressionSyntax>().FirstOrDefault();
        var method = expr?.AncestorsAndSelf().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (expr is null || method is null) return;

        var plan = Plan(expr, method, model, context.CancellationToken);
        if (plan is null) return;

        var title = $"Add Spec.Requires bounds so '{expr.WithoutTrivia()}' fits in {plan.TypeName}";
        context.RegisterCodeFix(
            CodeAction.Create(
                title,
                ct => AddAsync(context.Document, method, plan, ct),
                equivalenceKey: nameof(AddOverflowPreconditionCodeFixProvider)),
            diagnostic);
    }

    private sealed class BoundsPlan(string typeName, IReadOnlyList<(string Condition, string Because)> requirements)
    {
        public string TypeName { get; } = typeName;
        public IReadOnlyList<(string Condition, string Because)> Requirements { get; } = requirements;
    }

    private static BoundsPlan? Plan(BinaryExpressionSyntax expr, BaseMethodDeclarationSyntax method, SemanticModel model, CancellationToken ct)
    {
        if (!expr.IsKind(SyntaxKind.AddExpression) && !expr.IsKind(SyntaxKind.SubtractExpression) && !expr.IsKind(SyntaxKind.MultiplyExpression))
        {
            return null;
        }

        var type = model.GetTypeInfo(expr, ct).Type;
        if (type?.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Int64)) return null;
        var isLong = type.SpecialType == SpecialType.System_Int64;
        var (min, max) = isLong ? (long.MinValue, long.MaxValue) : (int.MinValue, int.MaxValue);

        var left = Operand(expr.Left, type, method, model, ct);
        var right = Operand(expr.Right, type, method, model, ct);
        if (left is null || right is null) return null;

        // Constant bounds for each parameter operand: [lo, hi] such that the result of the operation always fits.
        var bounds = new Dictionary<string, (long Lo, long Hi)>(StringComparer.Ordinal);
        void Bound(OperandInfo o, long lo, long hi)
        {
            if (o.Name is null) return;
            bounds[o.Name] = bounds.TryGetValue(o.Name, out var old) ? (Math.Max(old.Lo, lo), Math.Min(old.Hi, hi)) : (lo, hi);
        }

        var op = expr.Kind();
        if (left.Name is not null && right.Name is not null)
        {
            if (op == SyntaxKind.MultiplyExpression)
            {
                var r = isLong ? 3037000499L : 46340L;
                Bound(left, -r, r);
                Bound(right, -r, r);
            }
            else
            {
                var r = isLong ? 4000000000000000000L : 1000000000L;
                Bound(left, -r, r);
                Bound(right, -r, r);
            }
        }
        else if (left.Name is not null || right.Name is not null)
        {
            var param = left.Name is not null ? left : right;
            var other = left.Name is not null ? right.Value : left.Value;
            var paramIsLeft = left.Name is not null;
            if (!TryBoundAgainstConstant(op, paramIsLeft, other, min, max, out var lo, out var hi)) return null;
            Bound(param, lo, hi);
        }
        else
        {
            return null;
        }

        var reqs = new List<(string, string)>();
        foreach (var kv in bounds.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var (lo, hi) = kv.Value;
            if (lo > hi) return null;
            var name = kv.Key;
            var cond = lo == min ? $"{name} <= {Literal(hi)}"
                : hi == max ? $"{name} >= {Literal(lo)}"
                : $"{name} >= {Literal(lo)} && {name} <= {Literal(hi)}";
            reqs.Add((cond, $"Keeps `{expr.WithoutTrivia()}` within the range of {(isLong ? "long" : "int")}."));
        }

        return reqs.Count == 0 ? null : new BoundsPlan(isLong ? "long" : "int", reqs);
    }

    /// <summary>Bounds on <c>p</c> for <c>p op c</c> or <c>c op p</c> so the result fits <c>[min, max]</c>.</summary>
    private static bool TryBoundAgainstConstant(SyntaxKind op, bool paramIsLeft, long c, long min, long max, out long lo, out long hi)
    {
        lo = min;
        hi = max;
        // All arithmetic in decimal: the bounds can sit at the edge of long.
        decimal dmin = min, dmax = max, dc = c, dlo = min, dhi = max;
        switch (op)
        {
            case SyntaxKind.AddExpression: // p + c  /  c + p
                dlo = dmin - dc;
                dhi = dmax - dc;
                break;
            case SyntaxKind.SubtractExpression when paramIsLeft: // p - c
                dlo = dmin + dc;
                dhi = dmax + dc;
                break;
            case SyntaxKind.SubtractExpression: // c - p  fits when  min <= c - p <= max
                dlo = dc - dmax;
                dhi = dc - dmin;
                break;
            case SyntaxKind.MultiplyExpression:
                if (dc == 0) return false;
                var m = Math.Abs(dc);
                // |p| <= floor(max / |c|) keeps the product inside [-max, max], which is inside the type's range.
                var r = decimal.Floor(dmax / m);
                dlo = -r;
                dhi = r;
                break;
            default:
                return false;
        }

        lo = (long)Math.Max(dlo, dmin);
        hi = (long)Math.Min(dhi, dmax);
        return true;
    }

    private static string Literal(long v)
    {
        if (v == long.MinValue) return "long.MinValue";
        if (v == int.MinValue) return "int.MinValue";
        if (v == int.MaxValue) return "int.MaxValue";
        if (v == long.MaxValue) return "long.MaxValue";
        return v.ToString(System.Globalization.CultureInfo.InvariantCulture) + (v > int.MaxValue || v < int.MinValue ? "L" : "");
    }

    private sealed record OperandInfo(string? Name, long Value);

    private static OperandInfo? Operand(ExpressionSyntax e, ITypeSymbol type, BaseMethodDeclarationSyntax method, SemanticModel model, CancellationToken ct)
    {
        while (e is ParenthesizedExpressionSyntax p) e = p.Expression;

        if (e is LiteralExpressionSyntax { Token.Value: int or long } lit)
        {
            return new OperandInfo(null, Convert.ToInt64(lit.Token.Value));
        }

        if (e is IdentifierNameSyntax id &&
            model.GetSymbolInfo(id, ct).Symbol is IParameterSymbol { RefKind: RefKind.None } parameter &&
            SymbolEqualityComparer.Default.Equals(parameter.Type, type) &&
            parameter.ContainingSymbol.DeclaringSyntaxReferences.Any(r => r.GetSyntax(ct) == method) &&
            !IsAssigned(method, parameter, model, ct))
        {
            return new OperandInfo(parameter.Name, 0);
        }

        return null;
    }

    /// <summary>True when the method writes to the parameter, so the precondition (about its entry value) would not describe it.</summary>
    private static bool IsAssigned(BaseMethodDeclarationSyntax method, IParameterSymbol parameter, SemanticModel model, CancellationToken ct)
    {
        foreach (var id in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Identifier.ValueText != parameter.Name) continue;
            if (!SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(id, ct).Symbol, parameter)) continue;
            var parent = id.Parent;
            switch (parent)
            {
                case AssignmentExpressionSyntax a when a.Left == id:
                case PrefixUnaryExpressionSyntax u when u.IsKind(SyntaxKind.PreIncrementExpression) || u.IsKind(SyntaxKind.PreDecrementExpression):
                case PostfixUnaryExpressionSyntax:
                case ArgumentSyntax { RefOrOutKeyword.RawKind: not 0 }:
                    return true;
            }
        }
        return false;
    }

    private static async Task<Document> AddAsync(Document document, BaseMethodDeclarationSyntax method, BoundsPlan plan, CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null) return document;

        var withBody = ContractBlock.WithBlockBody(method);
        if (withBody.Body is not { } body) return document;

        var leading = ContractBlock.Leading(body);
        // After the last leading Spec.Requires / Spec.RequiresWhen; before anything else in the contract block.
        var at = 0;
        for (var i = 0; i < leading.Count; i++)
        {
            if (ContractBlock.SpecCallName(leading[i]) is "Requires" or "RequiresWhen") at = i + 1;
        }

        var inserts = plan.Requirements
            .Where(r => !body.Statements.Take(leading.Count).Any(s => s.ToString().Contains(r.Condition)))
            .Select(r => ContractBlock.SpecStatement("Requires", r.Condition, r.Because))
            .ToList();
        if (inserts.Count == 0) return document;

        var newBody = body.WithStatements(body.Statements.InsertRange(at, inserts));
        var newMethod = withBody.WithBody(newBody).WithAdditionalAnnotations(Formatter.Annotation);
        var newRoot = root.ReplaceNode(method, newMethod);
        return await Formatter.FormatAsync(document.WithSyntaxRoot(newRoot), Formatter.Annotation, cancellationToken: ct).ConfigureAwait(false);
    }
}
