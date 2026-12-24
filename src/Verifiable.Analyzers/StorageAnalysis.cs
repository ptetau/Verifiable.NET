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
    internal static ISymbol? LeftUnset(ITypeSymbol type, ICollection<string> set, CageEntrySettings settings, Compilation compilation, CancellationToken cancellationToken)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var unset = current.GetMembers().Where(m => IsOwnMember(m) && !set.Contains(m.Name))
                .FirstOrDefault(m => IsUnsafeUnset(m, settings, compilation, cancellationToken));
            if (unset is not null)
            {
                return unset;
            }
        }

        return null;
    }

    private static bool IsOwnMember(ISymbol member) => !member.IsStatic && !member.IsImplicitlyDeclared;

    private static bool IsUnsafeUnset(ISymbol member, CageEntrySettings settings, Compilation compilation, CancellationToken cancellationToken) =>
        StoredType(member) is { } stored && DefaultMayBreakAFact(member, stored, settings) && !IsAlwaysSet(member, compilation, cancellationToken);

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
    /// Whether <paramref name="symbol"/> is set before anything can read it: it has an initializer or is a positional
    /// record's parameter, is <see langword="required"/>, or is assigned on every path of the static constructor (a static
    /// one) or of every constructor its type declares (<see cref="ConstructorAssignment"/>). A hand-written copy constructor
    /// runs no initializer, and <c>[SetsRequiredMembers]</c> lets a caller leave a required member out, so each of those
    /// must assign it. A struct that declares no constructor is made by <c>new()</c> or <see langword="default"/>, which are
    /// checked where they are written.
    /// </summary>
    internal static bool IsAlwaysSet(ISymbol symbol, Compilation compilation, CancellationToken cancellationToken)
    {
        if (symbol.ContainingType is not { } type)
        {
            return false;
        }

        var constructors = (symbol.IsStatic ? type.StaticConstructors : type.InstanceConstructors).Where(c => !c.IsImplicitlyDeclared).ToList();
        bool Assigned(IMethodSymbol c) => ConstructorAssignment.Assigns(c, symbol, compilation, cancellationToken);
        if (HasInitializer(symbol, cancellationToken))
        {
            return constructors.Where(IsCopyConstructor).All(Assigned);
        }

        if (IsRequired(symbol))
        {
            return constructors.Where(c => IsCopyConstructor(c) || SetsRequiredMembers(c)).All(Assigned);
        }

        return constructors.Count == 0 ? !symbol.IsStatic && type.IsValueType : constructors.TrueForAll(Assigned);
    }

    internal static bool IsRequired(ISymbol symbol) => symbol is IFieldSymbol { IsRequired: true } or IPropertySymbol { IsRequired: true };

    internal static bool HasInitializer(ISymbol symbol, CancellationToken cancellationToken) =>
        symbol.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) switch
        {
            VariableDeclaratorSyntax declarator => declarator.Initializer is not null,
            PropertyDeclarationSyntax property => property.Initializer is not null,
            ParameterSyntax => true,
            _ => false,
        });

    internal static bool IsCopyConstructor(IMethodSymbol constructor) =>
        !constructor.IsStatic && constructor.ContainingType.IsRecord && constructor.Parameters.Length == 1 &&
        SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, constructor.ContainingType);

    internal static bool SetsRequiredMembers(IMethodSymbol constructor) =>
        constructor.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(),
            "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute", StringComparison.Ordinal));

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
