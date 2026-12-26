using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.CodeFixes;

/// <summary>
/// Writes the form of a type with a rule (#366, VER010): an explicit constructor that ends with
/// <c>VerifiableEntry.Built(this)</c>, with each <c>with</c> and named argument on it rewritten across the solution. It is
/// offered only where the rewrite keeps what the code does (<see cref="RuledFormRewrite"/>).
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RuledFormCodeFixProvider)), Shared]
public sealed class RuledFormCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ["VER010"];

    /// <summary>None: each fix edits the whole solution, so two computed apart may not merge.</summary>
    public override FixAllProvider? GetFixAllProvider() => null;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        var model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (root?.FindNode(context.Span).FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } declaration ||
            model?.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol type)
        {
            return;
        }

        var changed = await RuledFormRewrite.RunAsync(context.Document.Project, type, context.CancellationToken).ConfigureAwait(false);
        if (changed is not { } fix)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                // Projects outside this solution are not read, so a class of theirs that derives from it is not seen.
                title: fix.Sealed
                    ? "Check the rule in an explicit constructor, and seal the class (a class of another solution that derives from it stops compiling)"
                    : "Check the rule in an explicit constructor",
                createChangedSolution: _ => Task.FromResult(fix.Changed),
                equivalenceKey: nameof(RuledFormCodeFixProvider)),
            context.Diagnostics);
    }
}
