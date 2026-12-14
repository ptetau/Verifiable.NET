using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers;

/// <summary>
/// Where a field, an auto-property or a struct built without a constructor can be left at its <see langword="default"/> (#333): a
/// value made there of a type whose default may break an entry fact (<see cref="CageEntryContract.IsNonDefaultable"/>) is
/// a <see langword="default"/> made by code that is not proved.
/// </summary>
internal static class StorageAnalysis
{
    /// <summary>The type of what <paramref name="symbol"/> stores: a field that is not a constant, or an auto-property.</summary>
    internal static ITypeSymbol? StoredType(ISymbol symbol) => symbol switch
    {
        IFieldSymbol { IsConst: false } field => field.Type,
        IPropertySymbol property when IsAutoProperty(property) => property.Type,
        _ => null,
    };

    private static bool IsAutoProperty(IPropertySymbol property) =>
        property.ContainingType?.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property)) == true;

    /// <summary>
    /// Whether <paramref name="method"/> is the getter of an auto-property, which only reads its backing field: the property
    /// stores a field and the getter has no body of its own (not a <c>get =&gt; field ...</c> one).
    /// </summary>
    internal static bool IsAutoGetter(IMethodSymbol method) =>
        method is { MethodKind: MethodKind.PropertyGet, AssociatedSymbol: IPropertySymbol property } &&
        IsAutoProperty(property) &&
        !method.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null } or ArrowExpressionClauseSyntax);

    /// <summary>
    /// Whether <paramref name="symbol"/> is set before anything can read it: it is <see langword="required"/>, has an
    /// initializer, is a positional record's parameter, or is set by a top-level assignment in every constructor of its type
    /// that does not call another of them. A struct without constructors of its own is made by <c>new()</c> or <see langword="default"/>,
    /// which are checked where they are written.
    /// </summary>
    internal static bool IsAlwaysSet(ISymbol symbol, CancellationToken cancellationToken)
    {
        if (symbol is IFieldSymbol { IsRequired: true } or IPropertySymbol { IsRequired: true })
        {
            return true;
        }

        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(cancellationToken) switch
            {
                VariableDeclaratorSyntax declarator => declarator.Initializer is not null,
                PropertyDeclarationSyntax property => property.Initializer is not null,
                ParameterSyntax => true,
                _ => false,
            })
            {
                return true;
            }
        }

        if (symbol.IsStatic || symbol.ContainingType is not { } type)
        {
            return false;
        }

        var constructors = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).ToList();
        if (constructors.Count == 0)
        {
            return type.IsValueType;
        }

        return constructors.TrueForAll(c => c.DeclaringSyntaxReferences.Any(r =>
            r.GetSyntax(cancellationToken) is ConstructorDeclarationSyntax declaration &&
            (declaration.Initializer is { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.ThisConstructorInitializer } ||
             SetsAtTopLevel(declaration, symbol.Name))));
    }

    /// <summary>Whether a constructor's body assigns <paramref name="name"/> (or <c>this.name</c>) in a statement of its own, not under a condition.</summary>
    private static bool SetsAtTopLevel(ConstructorDeclarationSyntax constructor, string name)
    {
        if (constructor.ExpressionBody?.Expression is AssignmentExpressionSyntax arrow)
        {
            return Assigns(arrow, name);
        }

        return constructor.Body?.Statements.OfType<ExpressionStatementSyntax>().Any(s => s.Expression is AssignmentExpressionSyntax assignment && Assigns(assignment, name)) == true;
    }

    private static bool Assigns(AssignmentExpressionSyntax assignment, string name) =>
        assignment.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SimpleAssignmentExpression) &&
        assignment.Left switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText == name,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var member } => member.Identifier.ValueText == name,
            _ => false,
        };

    /// <summary>
    /// Whether a struct of <paramref name="type"/> built by its implicit parameterless constructor and <paramref name="initializer"/>
    /// leaves a part whose default may break a fact at its default: a part that is a reference its type says is not null, a
    /// <c>[NonDefault]</c> array, or a value of a type whose default may break a fact, which the initializer does not set.
    /// </summary>
    internal static bool LeavesUnsafeDefault(ITypeSymbol type, IObjectOrCollectionInitializerOperation initializer, CageEntrySettings settings)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assignment in initializer.Initializers.OfType<ISimpleAssignmentOperation>())
        {
            if (assignment.Target is IMemberReferenceOperation { Member: var member })
            {
                set.Add(member.Name);
            }
        }

        foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst))
        {
            var name = field.AssociatedSymbol?.Name ?? field.Name;
            if (!set.Contains(name) &&
                (CageEntryContract.IsNonNull(field.Type, field.OriginalDefinition.Type) ||
                 VerifiableSymbolHelpers.IsNonDefaultMember(field.AssociatedSymbol ?? field, field.ContainingType, settings.NonDefaultArrays) ||
                 CageEntryContract.IsNonDefaultable(field.Type, settings)))
            {
                return true;
            }
        }

        return false;
    }
}
