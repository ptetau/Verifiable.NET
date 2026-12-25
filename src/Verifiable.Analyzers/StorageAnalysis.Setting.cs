using System;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Analyzers;

/// <summary>What a type stores and what sets it: the part of <see cref="StorageAnalysis"/> the generators compile too.</summary>
internal static partial class StorageAnalysis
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
}
