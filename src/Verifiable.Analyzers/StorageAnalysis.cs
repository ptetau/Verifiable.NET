using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
    /// Whether the <see langword="default"/> of <paramref name="symbol"/>, which stores a <paramref name="type"/>, may break
    /// a fact code assumes of what it reads there.
    /// </summary>
    internal static bool DefaultMayBreakAFact(ISymbol symbol, ITypeSymbol type, CageEntrySettings settings)
    {
        var declared = symbol switch
        {
            IFieldSymbol field => field.OriginalDefinition.Type,
            IPropertySymbol property => property.OriginalDefinition.Type,
            _ => type,
        };
        return CageEntryContract.IsNonNull(type, declared) ||
               VerifiableSymbolHelpers.IsNonDefaultMember(symbol, symbol.ContainingType, settings.NonDefaultArrays) ||
               CageEntryContract.IsNonDefaultable(type, settings);
    }

    /// <summary>
    /// A member of the class <paramref name="type"/>, or of a base, that <c>new()</c> with <paramref name="set"/> assigned
    /// leaves at a default that may break a fact, or null. For a constructor the compiler wrote, which sets nothing.
    /// </summary>
    internal static ISymbol? LeftUnset(ITypeSymbol type, ICollection<string> set, CageEntrySettings settings, CancellationToken cancellationToken)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var unset = current.GetMembers().Where(m => IsOwnMember(m) && !set.Contains(m.Name))
                .FirstOrDefault(m => IsUnsafeUnset(m, settings, cancellationToken));
            if (unset is not null)
            {
                return unset;
            }
        }

        return null;
    }

    private static bool IsOwnMember(ISymbol member) => !member.IsStatic && !member.IsImplicitlyDeclared;

    private static bool IsUnsafeUnset(ISymbol member, CageEntrySettings settings, CancellationToken cancellationToken) =>
        StoredType(member) is { } stored && DefaultMayBreakAFact(member, stored, settings) && !IsAlwaysSet(member, cancellationToken);

    /// <summary>The names of the members an object initializer assigns.</summary>
    internal static HashSet<string> Assigned(IObjectOrCollectionInitializerOperation? initializer) => new(
        (initializer?.Initializers.OfType<ISimpleAssignmentOperation>() ?? [])
        .Select(a => a.Target).OfType<IMemberReferenceOperation>().Select(m => m.Member.Name),
        StringComparer.Ordinal);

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
    /// initializer, is a positional record's parameter, or is assigned on every path of the static constructor (a static one)
    /// or of every constructor of its type that does not call another of them. A struct without constructors of its own is
    /// made by <c>new()</c> or <see langword="default"/>, which are checked where they are written.
    /// </summary>
    internal static bool IsAlwaysSet(ISymbol symbol, CancellationToken cancellationToken)
    {
        if (IsRequiredOrInitialized(symbol, cancellationToken))
        {
            return true;
        }

        if (symbol.ContainingType is not { } type)
        {
            return false;
        }

        if (symbol.IsStatic)
        {
            return type.StaticConstructors.Any(c => AssignsOnEveryPath(c, symbol, cancellationToken));
        }

        var constructors = type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared).ToList();
        if (constructors.Count == 0)
        {
            return type.IsValueType;
        }

        return constructors.TrueForAll(c => AssignsOnEveryPath(c, symbol, cancellationToken));
    }

    private static bool IsRequiredOrInitialized(ISymbol symbol, CancellationToken cancellationToken) =>
        symbol is IFieldSymbol { IsRequired: true } or IPropertySymbol { IsRequired: true } ||
        symbol.DeclaringSyntaxReferences.Any(r => HasInitializer(r.GetSyntax(cancellationToken)));

    private static bool HasInitializer(SyntaxNode declaration) => declaration switch
    {
        VariableDeclaratorSyntax declarator => declarator.Initializer is not null,
        PropertyDeclarationSyntax property => property.Initializer is not null,
        ParameterSyntax => true,
        _ => false,
    };

    private static bool AssignsOnEveryPath(IMethodSymbol constructor, ISymbol member, CancellationToken cancellationToken) =>
        constructor.DeclaringSyntaxReferences.Any(r => AssignsOnEveryPath(r.GetSyntax(cancellationToken), member));

    private static bool AssignsOnEveryPath(SyntaxNode declaration, ISymbol member)
    {
        if (declaration is not ConstructorDeclarationSyntax constructor)
        {
            return false;
        }

        if (constructor.Initializer is { RawKind: (int)SyntaxKind.ThisConstructorInitializer })
        {
            return true;
        }

        return constructor.ExpressionBody is { } arrow
            ? Assigns(arrow.Expression, member)
            : constructor.Body is { } body && Sets(body, member);
    }

    /// <summary>Whether every way through <paramref name="statement"/> that does not throw assigns <paramref name="member"/>. A shape not listed does not.</summary>
    private static bool Sets(StatementSyntax statement, ISymbol member) => statement switch
    {
        ExpressionStatementSyntax expression => Assigns(expression.Expression, member),
        BlockSyntax block => SetsInOrder(block.Statements, member),
        IfStatementSyntax { Else: { } otherwise } branch => Sets(branch.Statement, member) && Sets(otherwise.Statement, member),
        TryStatementSyntax attempt =>
            (attempt.Finally is { } last && Sets(last.Block, member)) ||
            (Sets(attempt.Block, member) && attempt.Catches.All(c => Sets(c.Block, member))),
        LockStatementSyntax locked => Sets(locked.Statement, member),
        ThrowStatementSyntax => true,
        _ => false,
    };

    private static bool SetsInOrder(SyntaxList<StatementSyntax> statements, ISymbol member)
    {
        foreach (var statement in statements)
        {
            if (Sets(statement, member))
            {
                return true;
            }

            // A way out before the assignment.
            if (statement.DescendantNodesAndSelf(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Any(n => n is ReturnStatementSyntax or GotoStatementSyntax))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Whether evaluating <paramref name="expression"/> always assigns <paramref name="member"/>: by <c>=</c> (chained or deconstructing) or as an <see langword="out"/> argument.</summary>
    private static bool Assigns(ExpressionSyntax expression, ISymbol member) => expression switch
    {
        AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment =>
            Targets(assignment.Left, member) || Assigns(assignment.Right, member),
        InvocationExpressionSyntax call => call.ArgumentList.Arguments.Any(a => a.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) && Targets(a.Expression, member)),
        _ => false,
    };

    private static bool Targets(ExpressionSyntax target, ISymbol member) => target switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText == member.Name,
        MemberAccessExpressionSyntax { Expression: var qualifier, Name: var name } =>
            name.Identifier.ValueText == member.Name &&
            (member.IsStatic ? qualifier.ToString().EndsWith(member.ContainingType.Name, StringComparison.Ordinal) : qualifier is ThisExpressionSyntax),
        TupleExpressionSyntax tuple => tuple.Arguments.Any(a => Targets(a.Expression, member)),
        _ => false,
    };

    /// <summary>
    /// Whether a struct of <paramref name="type"/> built by its implicit parameterless constructor and <paramref name="initializer"/>
    /// leaves a part whose default may break a fact at its default: a part that is a reference its type says is not null, a
    /// <c>[NonDefault]</c> array, or a value of a type whose default may break a fact, which the initializer does not set.
    /// </summary>
    internal static bool LeavesUnsafeDefault(ITypeSymbol type, IObjectOrCollectionInitializerOperation initializer, CageEntrySettings settings)
    {
        var set = Assigned(initializer);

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
