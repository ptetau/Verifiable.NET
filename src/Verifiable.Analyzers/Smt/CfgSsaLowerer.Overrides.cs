using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The nearest overridden method, or an interface method this one implements, that has a <c>Spec.Requires</c> or
    /// <c>Spec.Ensures</c>, if any. A virtual call is proved against the base method's contracts, and a call through the
    /// interface against the interface method's, so an override or implementation must not silently differ from them
    /// (#150: implementations were not looked at).
    /// </summary>
    internal static IMethodSymbol? FindContractedOverriddenMethod(Compilation compilation, IMethodSymbol method)
    {
        for (var baseMethod = method.OverriddenMethod; baseMethod is not null; baseMethod = baseMethod.OverriddenMethod)
        {
            if (HasContract(compilation, baseMethod))
            {
                return baseMethod;
            }
        }

        if (method.IsStatic || method.ContainingType is not { } type)
        {
            return null;
        }

        foreach (var iface in type.AllInterfaces)
        {
            foreach (var member in iface.GetMembers().OfType<IMethodSymbol>())
            {
                if (!member.IsStatic && !SymbolEqualityComparer.Default.Equals(member, method) &&
                    SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), method) &&
                    HasContract(compilation, member))
                {
                    return member;
                }
            }
        }

        return null;
    }

    private static bool HasContract(Compilation compilation, IMethodSymbol method)
    {
        var specs = ExtractMethodSpecs(compilation, method, default);
        return specs.Requires.Count > 0 || specs.Ensures.Count > 0;
    }
}
