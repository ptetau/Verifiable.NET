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
/// Adds the missing <c>Spec.Decreases(measure, because)</c> to a <c>for</c>, <c>while</c> or <c>do</c> loop or to a
/// recursive method (fixes the <c>VER101</c> "has no <c>Spec.Decreases(...)</c>").
/// </summary>
/// <remarks>
/// <para>
/// When a measure can be read off the code, it is used: <c>n - i</c> for <c>for (...; i &lt; n; i++)</c> (and the
/// mirrored and <c>&lt;=</c>/<c>&gt;</c>/<c>&gt;=</c> forms), or the parameter that every recursive call passes as
/// <c>p - c</c> or <c>p / c</c>. Otherwise the fix writes <c>Spec.Decreases(/* TODO measure */ TODO_MEASURE, ...)</c>:
/// <c>TODO_MEASURE</c> is not declared, so the code does not compile until a person picks the measure.
/// </para>
/// <para>
/// The fix only adds a contract. The analyzer then proves, or refutes, that the measure is non-negative and goes down,
/// so a wrong guess shows up as the next diagnostic. It never adds anything that switches checking off.
/// </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddDecreasesCodeFixProvider)), Shared]
public sealed class AddDecreasesCodeFixProvider : CodeFixProvider
{
    private const string Placeholder = "/* TODO measure */ TODO_MEASURE";
    private const string PlaceholderBecause = "TODO: say why the measure goes down.";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["VER101"];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];
        var message = diagnostic.GetMessage();
        if (message.IndexOf("no `Spec.Decreases(...)`", StringComparison.Ordinal) < 0)
        {
            return;
        }

        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null || model is null) return;

        var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
        var isLoop = message.IndexOf(" loop in `", StringComparison.Ordinal) >= 0;

        Func<CancellationToken, Task<Document>>? apply = null;
        string? title = null;
        if (isLoop)
        {
            var loop = node.AncestorsAndSelf().FirstOrDefault(n => n is ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax) as StatementSyntax;
            if (loop is null) return;
            var (measure, because) = InferLoopMeasure(loop, model);
            title = measure is null ? "Add a Spec.Decreases placeholder to fill in" : $"Add Spec.Decreases({measure})";
            apply = ct => AddToLoopAsync(context.Document, loop, measure ?? Placeholder, because ?? PlaceholderBecause, ct);
        }
        else
        {
            var method = node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
            if (method is null) return;
            if (method.Body is not null && ContractBlock.Leading(method.Body).Any(s => ContractBlock.SpecCallName(s) == "Decreases")) return;
            var (measure, because) = InferRecursionMeasure(method, model, context.CancellationToken);
            title = measure is null ? "Add a Spec.Decreases placeholder to fill in" : $"Add Spec.Decreases({measure})";
            apply = ct => AddToMethodAsync(context.Document, method, measure ?? Placeholder, because ?? PlaceholderBecause, ct);
        }

        context.RegisterCodeFix(
            CodeAction.Create(title, apply, equivalenceKey: nameof(AddDecreasesCodeFixProvider) + ":" + title),
            diagnostic);
    }

    // ---- loops ----

    private static (string? Measure, string? Because) InferLoopMeasure(StatementSyntax loop, SemanticModel model)
    {
        var (condition, body, steps) = loop switch
        {
            ForStatementSyntax f => (f.Condition, f.Statement, f.Incrementors.ToList()),
            WhileStatementSyntax w => (w.Condition, w.Statement, BodySteps(w.Statement)),
            DoStatementSyntax d => ((ExpressionSyntax?)d.Condition, d.Statement, BodySteps(d.Statement)),
            _ => ((ExpressionSyntax?)null, loop, new List<ExpressionSyntax>()),
        };
        if (condition is null) return (null, null);
        if (body is BlockSyntax b && ContractBlock.Leading(b).Any(s => ContractBlock.SpecCallName(s) == "Decreases")) return (null, null);

        foreach (var conjunct in Conjuncts(condition))
        {
            if (conjunct is not BinaryExpressionSyntax cmp ||
                !cmp.IsKind(SyntaxKind.LessThanExpression) && !cmp.IsKind(SyntaxKind.LessThanOrEqualExpression) &&
                !cmp.IsKind(SyntaxKind.GreaterThanExpression) && !cmp.IsKind(SyntaxKind.GreaterThanOrEqualExpression))
            {
                continue;
            }

            // Read "a < b" as "the smaller side climbs to the bigger side", whichever way round it is written.
            var lessIsLeft = cmp.IsKind(SyntaxKind.LessThanExpression) || cmp.IsKind(SyntaxKind.LessThanOrEqualExpression);
            var small = lessIsLeft ? cmp.Left : cmp.Right;
            var big = lessIsLeft ? cmp.Right : cmp.Left;
            var inclusive = cmp.IsKind(SyntaxKind.LessThanOrEqualExpression) || cmp.IsKind(SyntaxKind.GreaterThanOrEqualExpression);

            // The variable that is stepped up (small side) or down (big side).
            if (small is IdentifierNameSyntax up && steps.Any(s => StepOf(s, up.Identifier.ValueText) > 0) && IsIntegral(model, small) && IsIntegral(model, big))
            {
                return Build(Minus(big, small), inclusive, $"{up.Identifier.ValueText} moves toward {Text(big)}.");
            }
            if (big is IdentifierNameSyntax down && steps.Any(s => StepOf(s, down.Identifier.ValueText) < 0) && IsIntegral(model, small) && IsIntegral(model, big))
            {
                return Build(Minus(big, small), inclusive, $"{down.Identifier.ValueText} moves toward {Text(small)}.");
            }
        }

        return (null, null);

        static (string?, string?) Build(string measure, bool inclusive, string because) =>
            (inclusive ? measure + " + 1" : measure, because);
    }

    /// <summary>The statements at the top level of a loop body that may step a counter.</summary>
    private static List<ExpressionSyntax> BodySteps(StatementSyntax body)
    {
        var statements = body is BlockSyntax block ? block.Statements : SyntaxFactory.SingletonList(body);
        return statements.OfType<ExpressionStatementSyntax>().Select(s => s.Expression).ToList();
    }

    /// <summary>+1 if <paramref name="e"/> moves <paramref name="name"/> up, -1 if it moves it down, else 0.</summary>
    private static int StepOf(ExpressionSyntax e, string name)
    {
        bool Is(ExpressionSyntax x) => x is IdentifierNameSyntax id && id.Identifier.ValueText == name;
        static int PositiveLiteral(ExpressionSyntax x) =>
            x is LiteralExpressionSyntax { Token.Value: int v } && v > 0 ? 1 : 0;

        switch (e)
        {
            case PostfixUnaryExpressionSyntax p when Is(p.Operand):
                return p.IsKind(SyntaxKind.PostIncrementExpression) ? 1 : p.IsKind(SyntaxKind.PostDecrementExpression) ? -1 : 0;
            case PrefixUnaryExpressionSyntax p when Is(p.Operand):
                return p.IsKind(SyntaxKind.PreIncrementExpression) ? 1 : p.IsKind(SyntaxKind.PreDecrementExpression) ? -1 : 0;
            case AssignmentExpressionSyntax a when Is(a.Left) && a.IsKind(SyntaxKind.AddAssignmentExpression):
                return PositiveLiteral(a.Right);
            case AssignmentExpressionSyntax a when Is(a.Left) && a.IsKind(SyntaxKind.SubtractAssignmentExpression):
                return -PositiveLiteral(a.Right);
            case AssignmentExpressionSyntax a when Is(a.Left) && a.IsKind(SyntaxKind.SimpleAssignmentExpression) &&
                                                  a.Right is BinaryExpressionSyntax b && Is(b.Left):
                return b.IsKind(SyntaxKind.AddExpression) ? PositiveLiteral(b.Right) : b.IsKind(SyntaxKind.SubtractExpression) ? -PositiveLiteral(b.Right) : 0;
            default:
                return 0;
        }
    }

    private static IEnumerable<ExpressionSyntax> Conjuncts(ExpressionSyntax e)
    {
        while (e is ParenthesizedExpressionSyntax p) e = p.Expression;
        if (e is BinaryExpressionSyntax b && b.IsKind(SyntaxKind.LogicalAndExpression))
        {
            foreach (var l in Conjuncts(b.Left)) yield return l;
            foreach (var r in Conjuncts(b.Right)) yield return r;
        }
        else
        {
            yield return e;
        }
    }

    private static bool IsIntegral(SemanticModel model, ExpressionSyntax e) =>
        model.GetTypeInfo(e).Type?.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64
            or SpecialType.System_Int16 or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_UInt16;

    private static string Text(ExpressionSyntax e) => e.WithoutTrivia().ToString();

    private static string Wrapped(ExpressionSyntax e)
    {
        var text = Text(e);
        return e is IdentifierNameSyntax or LiteralExpressionSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax
            or ElementAccessExpressionSyntax or ParenthesizedExpressionSyntax
            ? text
            : "(" + text + ")";
    }

    /// <summary><c>big - small</c>, simplified when one side is the literal zero.</summary>
    private static string Minus(ExpressionSyntax big, ExpressionSyntax small)
    {
        if (big is LiteralExpressionSyntax { Token.Value: 0 }) return "-" + Wrapped(small);
        if (small is LiteralExpressionSyntax { Token.Value: 0 }) return Text(big);
        return $"{Wrapped(big)} - {Wrapped(small)}";
    }

    private static async Task<Document> AddToLoopAsync(Document document, StatementSyntax loop, string measure, string because, CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null) return document;

        var body = loop switch
        {
            ForStatementSyntax f => f.Statement,
            WhileStatementSyntax w => w.Statement,
            DoStatementSyntax d => d.Statement,
            _ => null,
        };
        if (body is null) return document;

        var block = body as BlockSyntax ?? SyntaxFactory.Block(body);
        var at = ContractBlock.Leading(block).Count;
        var newBlock = block.WithStatements(block.Statements.Insert(at, ContractBlock.SpecStatement("Decreases", measure, because)))
            .WithAdditionalAnnotations(Formatter.Annotation);
        var newRoot = root.ReplaceNode(body, newBlock);
        return await Formatter.FormatAsync(document.WithSyntaxRoot(newRoot), Formatter.Annotation, cancellationToken: ct).ConfigureAwait(false);
    }

    // ---- recursion ----

    private static (string? Measure, string? Because) InferRecursionMeasure(MethodDeclarationSyntax method, SemanticModel model, CancellationToken ct)
    {
        if (model.GetDeclaredSymbol(method, ct) is not { } symbol) return (null, null);

        var calls = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => model.GetSymbolInfo(i, ct).Symbol is IMethodSymbol m && SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, symbol.OriginalDefinition))
            .ToList();
        if (calls.Count == 0 || calls.Any(c => c.ArgumentList.Arguments.Any(a => a.NameColon is not null))) return (null, null);

        var ps = symbol.Parameters;
        bool Numeric(int i) => ps[i].Type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64;
        ExpressionSyntax? Arg(InvocationExpressionSyntax c, int i) => i < c.ArgumentList.Arguments.Count ? c.ArgumentList.Arguments[i].Expression : null;

        // A parameter every call passes smaller: p - c, p / c, p >> c.
        for (var i = 0; i < ps.Length; i++)
        {
            if (!Numeric(i)) continue;
            var name = ps[i].Name;
            if (calls.All(c => Arg(c, i) is { } a && Shrinks(a, name)))
            {
                return (name, $"{name} goes down at each call.");
            }
        }

        // A parameter every call passes larger (p + c), while another one is passed on unchanged: that one is the limit.
        for (var i = 0; i < ps.Length; i++)
        {
            if (!Numeric(i)) continue;
            var name = ps[i].Name;
            if (!calls.All(c => Arg(c, i) is { } a && Grows(a, name))) continue;
            for (var j = 0; j < ps.Length; j++)
            {
                if (j == i || !Numeric(j)) continue;
                var limit = ps[j].Name;
                if (calls.All(c => Arg(c, j) is IdentifierNameSyntax id && id.Identifier.ValueText == limit))
                {
                    return ($"{limit} - {name}", $"{name} moves toward {limit}.");
                }
            }
        }

        return (null, null);
    }

    private static bool Shrinks(ExpressionSyntax arg, string name)
    {
        while (arg is ParenthesizedExpressionSyntax p) arg = p.Expression;
        if (arg is not BinaryExpressionSyntax b || b.Left is not IdentifierNameSyntax id || id.Identifier.ValueText != name) return false;
        if (b.Right is not LiteralExpressionSyntax { Token.Value: int c }) return false;
        return (b.IsKind(SyntaxKind.SubtractExpression) && c > 0) ||
               (b.IsKind(SyntaxKind.DivideExpression) && c >= 2) ||
               (b.IsKind(SyntaxKind.RightShiftExpression) && c >= 1);
    }

    private static bool Grows(ExpressionSyntax arg, string name)
    {
        while (arg is ParenthesizedExpressionSyntax p) arg = p.Expression;
        return arg is BinaryExpressionSyntax b && b.IsKind(SyntaxKind.AddExpression) &&
               b.Left is IdentifierNameSyntax id && id.Identifier.ValueText == name &&
               b.Right is LiteralExpressionSyntax { Token.Value: int c } && c > 0;
    }

    private static async Task<Document> AddToMethodAsync(Document document, MethodDeclarationSyntax method, string measure, string because, CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        if (root is null) return document;

        var withBody = (MethodDeclarationSyntax)ContractBlock.WithBlockBody(method);
        if (withBody.Body is not { } body) return document;

        var at = ContractBlock.Leading(body).Count;
        var newBody = body.WithStatements(body.Statements.Insert(at, ContractBlock.SpecStatement("Decreases", measure, because)));
        var newMethod = withBody.WithBody(newBody).WithAdditionalAnnotations(Formatter.Annotation);
        var newRoot = root.ReplaceNode(method, newMethod);
        return await Formatter.FormatAsync(document.WithSyntaxRoot(newRoot), Formatter.Annotation, cancellationToken: ct).ConfigureAwait(false);
    }
}
