using System;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.CodeFixes;

/// <summary>
/// Rewrites direct unverified calls to <c>[InboundPort]</c> methods (<c>VER008</c>) to route through the generated <c>*Port</c> wrapper.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ScaffoldInboundPortCodeFixProvider)), Shared]
public sealed class ScaffoldInboundPortCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["VER008"];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];
        if (!diagnostic.Properties.TryGetValue("FixKind", out var fixKind) ||
            fixKind != "VER008_UsePort" ||
            !diagnostic.Properties.TryGetValue("PortType", out var portType) ||
            string.IsNullOrEmpty(portType) ||
            !diagnostic.Properties.TryGetValue("MethodName", out var methodName) ||
            string.IsNullOrEmpty(methodName))
        {
            return;
        }

        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
        var invocation = node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocation is null)
        {
            return;
        }

        var isStatic = !diagnostic.Properties.TryGetValue("IsStatic", out var staticProp) ||
                       !string.Equals(staticProp, "false", StringComparison.OrdinalIgnoreCase);

        context.RegisterCodeFix(
            CodeAction.Create(
                title: $"Route call through {portType}.{methodName}",
                createChangedDocument: _ => Task.FromResult(RewriteInvocation(context.Document, root, invocation, portType!, methodName!, isStatic)),
                equivalenceKey: nameof(ScaffoldInboundPortCodeFixProvider)),
            diagnostic);
    }

    private static Document RewriteInvocation(
        Document document,
        SyntaxNode root,
        InvocationExpressionSyntax invocation,
        string portType,
        string methodName,
        bool isStatic)
    {
        InvocationExpressionSyntax replacement;
        if (isStatic && invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            ExpressionSyntax newTarget = memberAccess.Expression switch
            {
                IdentifierNameSyntax => SyntaxFactory.IdentifierName(portType).WithTriviaFrom(memberAccess.Expression),
                MemberAccessExpressionSyntax outer => outer.WithName(SyntaxFactory.IdentifierName(portType).WithTriviaFrom(outer.Name)),
                _ => SyntaxFactory.IdentifierName(portType).WithTriviaFrom(memberAccess.Expression)
            };
            var updatedExpr = memberAccess.WithExpression(newTarget);
            replacement = invocation.WithExpression(updatedExpr);
        }
        else if (!isStatic && invocation.Expression is MemberAccessExpressionSyntax instAccess)
        {
            var newExpr = SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.IdentifierName(portType),
                    SyntaxFactory.IdentifierName(methodName))
                .WithTriviaFrom(instAccess);
            var instanceArg = SyntaxFactory.Argument(instAccess.Expression.WithoutTrivia());
            var newArgs = invocation.ArgumentList.Arguments.Insert(0, instanceArg);
            replacement = invocation
                .WithExpression(newExpr)
                .WithArgumentList(invocation.ArgumentList.WithArguments(newArgs));
        }
        else
        {
            var newExpr = SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.IdentifierName(portType),
                    SyntaxFactory.IdentifierName(methodName))
                .WithTriviaFrom(invocation.Expression);
            replacement = invocation.WithExpression(newExpr);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(invocation, replacement));
    }
}
