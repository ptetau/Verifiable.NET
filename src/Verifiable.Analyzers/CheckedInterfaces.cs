using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>
/// Interfaces marked <c>[Verifiable]</c> (decision 0019). Every type that lists one is proved to keep its rules, in each
/// project that uses Verifiable.NET (<see cref="CheckedInterfaceRule"/>), so a value may have one as its type and a call
/// through one relies on the rules of the interface's method.
/// </summary>
internal static class CheckedInterfaces
{
    internal static bool Is(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Interface } named &&
        VerifiableSymbolHelpers.HasAttribute(named, VerifiableSymbolHelpers.VerifiableAttr) && NotSupportedReason(named) is null;

    /// <summary>Why <paramref name="type"/> cannot be a checked interface whatever it is marked with, or <see langword="null"/>.</summary>
    internal static string? NotSupportedReason(INamedTypeSymbol type)
    {
        for (var at = type; at is not null; at = at.ContainingType)
        {
            if (at.TypeParameters.Length > 0) return "it is generic";
        }

        return type.GetMembers().Select(MemberReason).FirstOrDefault(reason => reason is not null);
    }

    private static string? MemberReason(ISymbol member) => member switch
    {
        _ when VerifiableSymbolHelpers.HasAttribute(member, VerifiableSymbolHelpers.InvariantAttr) =>
            $"'{member.Name}' is an [Invariant], which an interface cannot hold its types to (state the rule with Spec.Ensures in the member it is about)",
        { IsStatic: true } when member.IsAbstract || member.IsVirtual => $"'{member.Name}' is a static member each type supplies",
        { IsStatic: true } => null,
        IEventSymbol => $"'{member.Name}' is an event",
        IPropertySymbol { IsIndexer: true } => "it has an indexer",
        IPropertySymbol { SetMethod: not null } => $"'{member.Name}' can be set",
        IMethodSymbol { IsGenericMethod: true } => $"'{member.Name}' is generic",
        IMethodSymbol method when method.ReturnsByRef || method.ReturnsByRefReadonly || method.Parameters.Any(p => p.RefKind != RefKind.None) =>
            $"'{member.Name}' passes a value by reference",
        _ => null,
    };

    /// <summary>The checked interfaces that <paramref name="type"/> implements, listed by it, by a base class or by another interface.</summary>
    internal static IEnumerable<INamedTypeSymbol> ListedBy(INamedTypeSymbol type) => type.AllInterfaces.Where(Is);

    /// <summary>The members of <paramref name="contract"/> that a type supplies: its instance methods and its getters.</summary>
    internal static IEnumerable<IMethodSymbol> Members(INamedTypeSymbol contract) =>
        contract.GetMembers().OfType<IMethodSymbol>().Where(m =>
            m is { IsStatic: false, IsSealed: false, DeclaredAccessibility: not Accessibility.Private } && (m.IsAbstract || m.IsVirtual));

    /// <summary>
    /// The methods of checked interfaces that <paramref name="method"/> is the implementation of, itself or through a base method it
    /// overrides. Its contract holds theirs too.
    /// </summary>
    internal static ImmutableArray<IMethodSymbol> ImplementedBy(IMethodSymbol method)
    {
        if (method.IsStatic || method.ContainingType is null)
        {
            return [];
        }

        var found = ImmutableArray.CreateBuilder<IMethodSymbol>();
        for (var at = method.OriginalDefinition; at is not null; at = at.OverriddenMethod?.OriginalDefinition)
        {
            foreach (var member in ImplementedDirectlyBy(at).Where(m => !found.Contains(m, SymbolEqualityComparer.Default)))
            {
                found.Add(member);
            }
        }

        return found.ToImmutable();
    }

    private static IEnumerable<IMethodSymbol> ImplementedDirectlyBy(IMethodSymbol method)
    {
        var type = method.ContainingType;
        return type.TypeKind == TypeKind.Interface
            ? method.ExplicitInterfaceImplementations.Where(m => Is(m.ContainingType))
            : ListedBy(type).SelectMany(Members).Where(m => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m)?.OriginalDefinition, method));
    }

    /// <summary>
    /// Where the declaration of <paramref name="implementation"/> says less than that of <paramref name="member"/>, or <see langword="null"/>. A caller
    /// through the interface relies on what the interface's declaration says of a null, and C# only warns when the two differ.
    /// </summary>
    internal static string? DifferenceInDeclaration(IMethodSymbol member, IMethodSymbol implementation)
    {
        if (!SameValue(member.ReturnType, member.GetReturnTypeAttributes(), implementation.ReturnType, implementation.GetReturnTypeAttributes()) ||
            !SameAttributes(OnTheMember(member), OnTheMember(implementation)))
        {
            return "its result";
        }

        for (var i = 0; i < member.Parameters.Length && i < implementation.Parameters.Length; i++)
        {
            var (promised, own) = (member.Parameters[i], implementation.Parameters[i]);
            if (!SameValue(promised.Type, promised.GetAttributes(), own.Type, own.GetAttributes())) return $"its parameter '{own.Name}'";
        }

        return null;
    }

    private static bool SameValue(ITypeSymbol first, ImmutableArray<AttributeData> onFirst, ITypeSymbol second, ImmutableArray<AttributeData> onSecond) =>
        SymbolEqualityComparer.IncludeNullability.Equals(first, second) && SameAttributes(onFirst, onSecond);

    private static bool SameAttributes(ImmutableArray<AttributeData> first, ImmutableArray<AttributeData> second) =>
        AboutTheValue(first).SequenceEqual(AboutTheValue(second), StringComparer.Ordinal);

    private static ImmutableArray<AttributeData> OnTheMember(IMethodSymbol method) =>
        method.GetAttributes().AddRange(method.AssociatedSymbol?.GetAttributes() ?? []);

    /// <summary>The attributes that say something of a value: <c>[NonDefault]</c>, <c>[AllowNull]</c>, <c>[MaybeNull]</c> and the like, and <c>[ConsumesObligation]</c>.</summary>
    private static IEnumerable<string> AboutTheValue(ImmutableArray<AttributeData> attributes) =>
        attributes.Select(a => a.AttributeClass?.ToDisplayString() ?? string.Empty)
            .Where(name => string.Equals(name, VerifiableSymbolHelpers.NonDefaultAttr, StringComparison.Ordinal) ||
                string.Equals(name, VerifiableSymbolHelpers.ConsumesObligationAttr, StringComparison.Ordinal) ||
                name.StartsWith("System.Diagnostics.CodeAnalysis.", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal);
}
