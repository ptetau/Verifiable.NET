using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.CodeFixes;

/// <summary>What the solution does with the type: what must be rewritten, and what rules the rewrite out.</summary>
internal sealed partial class RuledFormRewrite
{
    private sealed class Uses
    {
        /// <summary>A <c>with</c> or a named argument is on the type: neither is rewritten yet.</summary>
        public bool Rewritten { get; set; }

        /// <summary>The constructors called in a <c>[Verifiable]</c> scope.</summary>
        public ImmutableHashSet<string>.Builder ProvedCalls { get; } = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);

        public bool Deconstructed { get; set; }

        /// <summary>A property that becomes get-only is set, a type derives from this one, or a mapping targets it.</summary>
        public bool Blocked { get; set; }
    }

    /// <summary>Reads every document of the project and of the projects that reference it.</summary>
    private async Task<Uses?> ScanAsync()
    {
        var uses = new Uses();
        var solution = _project.Solution;
        var projects = solution.GetProjectDependencyGraph().GetProjectsThatTransitivelyDependOnThisProject(_project.Id).Append(_project.Id);
        foreach (var document in projects.SelectMany(id => solution.GetProject(id)!.Documents))
        {
            var model = await document.GetSemanticModelAsync(_cancel).ConfigureAwait(false);
            var root = await document.GetSyntaxRootAsync(_cancel).ConfigureAwait(false);
            if (model is null || root is null)
            {
                return null;
            }

            foreach (var node in root.DescendantNodes())
            {
                Look(uses, model, node);
            }
        }

        return uses;
    }

    private void Look(Uses uses, SemanticModel model, SyntaxNode node)
    {
        switch (node)
        {
            case WithExpressionSyntax with:
                uses.Rewritten |= IsThisType(model.GetTypeInfo(with, _cancel).Type);
                break;
            case ArgumentSyntax { NameColon.Name: var name } when model.GetSymbolInfo(name, _cancel).Symbol is IParameterSymbol parameter:
                uses.Rewritten |= parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } named &&
                    IsThisType(named.ContainingType);
                break;
            case IdentifierNameSyntax identifier when _parts.Exists(p => string.Equals(p.Symbol.Name, identifier.Identifier.ValueText, StringComparison.Ordinal)):
                uses.Blocked |= model.GetSymbolInfo(identifier, _cancel).Symbol is IPropertySymbol property &&
                    IsThisType(property.ContainingType) && IsWritten(identifier);
                break;
            case BaseTypeSyntax baseType when !_type.IsValueType:
                uses.Blocked |= IsThisType(model.GetTypeInfo(baseType.Type, _cancel).Type);
                break;
            case AttributeSyntax attribute when _type.IsValueType && attribute.Name.ToString().Contains("MapTo"):
                uses.Blocked |= attribute.Parent?.Parent?.ToString().IndexOf(_type.Name, StringComparison.Ordinal) >= 0;
                break;
            case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } assignment:
                uses.Deconstructed |= Deconstructs(model.GetDeconstructionInfo(assignment));
                break;
            case ForEachVariableStatementSyntax loop:
                uses.Deconstructed |= Deconstructs(model.GetDeconstructionInfo(loop));
                break;
            case RecursivePatternSyntax { PositionalPatternClause: not null } pattern:
                uses.Deconstructed |= model.GetOperation(pattern, _cancel) is IRecursivePatternOperation { DeconstructSymbol: IMethodSymbol method } &&
                    IsThisType(method.ContainingType);
                break;
            case InvocationExpressionSyntax call when model.GetSymbolInfo(call, _cancel).Symbol is IMethodSymbol { Name: "Deconstruct" } called:
                uses.Deconstructed |= IsThisType(called.ContainingType);
                break;
        }

        if (node is BaseObjectCreationExpressionSyntax creation)
        {
            NoteVerifiedCall(uses, model, creation);
        }
    }

    private void NoteVerifiedCall(Uses uses, SemanticModel model, BaseObjectCreationExpressionSyntax creation)
    {
        if (model.GetSymbolInfo(creation, _cancel).Symbol is IMethodSymbol constructor && IsThisType(constructor.ContainingType) &&
            model.GetEnclosingSymbol(creation.SpanStart, _cancel) is { } caller && InChain(caller, "Verifiable"))
        {
            uses.ProvedCalls.Add(Key(constructor));
        }
    }

    private bool IsThisType(ITypeSymbol? type) => type is INamedTypeSymbol named && string.Equals(Key(named), Key(_type), StringComparison.Ordinal);

    private bool Deconstructs(DeconstructionInfo info) =>
        info.Method is { } method && IsThisType(method.ContainingType) || info.Nested.Any(Deconstructs);

    /// <summary>Whether the member named is assigned, but by a <c>with</c>.</summary>
    private static bool IsWritten(ExpressionSyntax name)
    {
        var target = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
        while (target.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax tuple })
        {
            target = tuple;
        }

        return target.Parent switch
        {
            AssignmentExpressionSyntax assignment => assignment.Left == target && assignment.Parent?.Parent is not WithExpressionSyntax,
            PrefixUnaryExpressionSyntax prefix => prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression),
            PostfixUnaryExpressionSyntax postfix => postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression),
            _ => false,
        };
    }

    private bool UsesAreSafe(Uses uses)
    {
        if (_positional is null)
        {
            return !uses.Blocked;
        }

        // A positional record has a Deconstruct the compiler wrote. Verified code cannot declare one (`out` is VER001).
        var ownDeconstruct = _type.GetMembers("Deconstruct").OfType<IMethodSymbol>()
            .Any(m => !m.IsImplicitlyDeclared && m.Parameters.Length == _parts.Count);
        if (uses.Blocked || uses.Rewritten || uses.Deconstructed && !ownDeconstruct)
        {
            return false;
        }

        return true;
    }
}
