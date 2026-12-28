using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>Which declarations a dispatched call may run, decided by types alone.</summary>
internal static class VirtualDispatch
{
    /// <summary>
    /// Whether a value of static type <paramref name="receiver"/> may run a member declared by <paramref name="declaring"/>:
    /// whether a run-time type can derive from, or implement, both. "No" is answered only where C# rules that out, so a
    /// receiver not known (null), a type parameter, <see langword="dynamic"/> and an array are answered "yes". Type arguments are not
    /// compared.
    /// </summary>
    internal static bool MayRun(ITypeSymbol? receiver, INamedTypeSymbol declaring)
    {
        if (receiver is not INamedTypeSymbol { TypeKind: not TypeKind.Error } seen)
        {
            return true;
        }

        return (seen.TypeKind, declaring.TypeKind) switch
        {
            (TypeKind.Interface, TypeKind.Interface) => true,
            (TypeKind.Interface, _) => MayBe(declaring, seen),
            (_, TypeKind.Interface) => MayBe(seen, declaring),
            // Single inheritance: a run-time type derives from both only when one of the two derives from the other.
            _ => Derives(declaring, seen) || Derives(seen, declaring),
        };
    }

    /// <summary>Whether a value of the class or struct <paramref name="type"/> may implement <paramref name="contract"/>: a class that is not sealed may be derived from one that does.</summary>
    private static bool MayBe(INamedTypeSymbol type, INamedTypeSymbol contract) =>
        !(type.IsSealed || type.IsValueType) ||
        type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, contract.OriginalDefinition) ||
            // Such a type answers at run time for interfaces it does not list.
            string.Equals(i.ToDisplayString(), "System.Runtime.InteropServices.IDynamicInterfaceCastable", System.StringComparison.Ordinal));

    private static bool Derives(INamedTypeSymbol type, INamedTypeSymbol from)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, from.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }
}
