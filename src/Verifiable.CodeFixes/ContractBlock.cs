using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.CodeFixes;

/// <summary>Helpers shared by the code fixes that insert a <c>Spec.*</c> call into a method's leading contract block.</summary>
internal static class ContractBlock
{
    /// <summary>The name of the <c>Spec</c> member a statement calls (<c>Requires</c>, <c>Decreases</c>, ...), or null.</summary>
    public static string? SpecCallName(StatementSyntax statement) =>
        statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "Spec" } } ma } }
            ? ma.Name.Identifier.ValueText
            : null;

    /// <summary>The leading statements of <paramref name="body"/> that are <c>Spec.*</c> calls: the contract block.</summary>
    public static List<StatementSyntax> Leading(BlockSyntax body) =>
        body.Statements.TakeWhile(s => SpecCallName(s) is not null).ToList();

    /// <summary>Gives an expression-bodied member a block body (<c>return expr;</c>, or <c>expr;</c> for <c>void</c>).</summary>
    public static BaseMethodDeclarationSyntax WithBlockBody(BaseMethodDeclarationSyntax member)
    {
        if (member.Body is not null || member.ExpressionBody is not { } arrow)
        {
            return member;
        }

        var isVoid = member is MethodDeclarationSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } } || member is ConstructorDeclarationSyntax;
        StatementSyntax stmt = isVoid
            ? SyntaxFactory.ExpressionStatement(arrow.Expression.WithoutTrivia())
            : SyntaxFactory.ReturnStatement(arrow.Expression.WithoutTrivia());
        var block = SyntaxFactory.Block(stmt.WithAdditionalAnnotations(Microsoft.CodeAnalysis.Formatting.Formatter.Annotation))
            .WithAdditionalAnnotations(Microsoft.CodeAnalysis.Formatting.Formatter.Annotation);
        return member.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block);
    }

    /// <summary>Builds <c>Spec.Name(first, "because");</c>, marked for the formatter so it takes the surrounding indentation.</summary>
    public static StatementSyntax SpecStatement(string name, string first, string because) =>
        SyntaxFactory.ParseStatement($"Spec.{name}({first}, \"{because.Replace("\"", "\\\"")}\");")
            .WithAdditionalAnnotations(Microsoft.CodeAnalysis.Formatting.Formatter.Annotation);
}
