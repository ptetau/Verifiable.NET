using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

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
            // A checked interface's contract is one of the implementation's own (ExtractMethodSpecs).
            if (CheckedInterfaces.Is(iface)) continue;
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

    /// <summary>Whether <paramref name="method"/> itself states a contract, not one it takes on from a checked interface.</summary>
    internal static bool HasContract(Compilation compilation, IMethodSymbol method)
    {
        var specs = ExtractOwnSpecs(compilation, method, default);
        return specs.Requires.Count > 0 || specs.Ensures.Count > 0;
    }

    /// <summary>
    /// The checked interface's method that <paramref name="method"/> implements while it has a <c>Spec.Requires</c> of its own, if any. A
    /// caller through the interface does not know of that precondition.
    /// </summary>
    internal static IMethodSymbol? FindMethodNarrowedByRequires(Compilation compilation, IMethodSymbol method) =>
        CheckedInterfaces.ImplementedBy(method).FirstOrDefault() is { } promised && ExtractOwnSpecs(compilation, method, default).Requires.Count > 0 ? promised : null;

    /// <summary>The checked interface's method of another project that <paramref name="method"/> implements and that takes more than simple values, if any.</summary>
    internal static IMethodSymbol? FindMethodOfAnotherProject(Compilation compilation, IMethodSymbol method) =>
        CheckedInterfaces.ImplementedBy(method).FirstOrDefault(promised =>
            CrossAssemblyContractCache.IsForeign(compilation, promised) && promised.Parameters.Any(p => p.Type.SpecialType == SpecialType.None));

    /// <summary>
    /// Adds the contract of each checked interface's method that <paramref name="method"/> implements (decision 0019): its preconditions are
    /// what the implementation may rely on and its callers prove, its postconditions what the implementation must show.
    /// </summary>
    private static void AddContractsOfCheckedInterfaces(Compilation compilation, IMethodSymbol method, MethodSpecs specs)
    {
        foreach (var promised in CheckedInterfaces.ImplementedBy(method))
        {
            var theirs = ExtractOwnSpecs(compilation, promised, default);
            var at = method.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
            var from = $", a rule of {promised.ContainingType.Name}";
            specs.Requires.AddRange(theirs.Requires.Select(r => r with { StubMethod = r.StubMethod ?? promised }));
            specs.Ensures.AddRange(theirs.Ensures.Select(e => e with { StubMethod = e.StubMethod ?? promised, Location = at, DisplayText = e.DisplayText + from }));
            specs.Errors.AddRange(theirs.Errors.Select(e => (e.Contract, at, e.Error)));
        }
    }

    /// <summary>Gives the parameters of the checked interfaces' methods that the method implements the values its own have on entry.</summary>
    private void BindParametersOfCheckedInterfaces(BlockEnv env)
    {
        var entry = _method.Parameters.Select(p => _entryParamVars[p]).ToList();
        foreach (var stub in _currentSpecs.Requires.Select(r => r.StubMethod).Concat(_currentSpecs.Ensures.Select(e => e.StubMethod)).OfType<IMethodSymbol>())
        {
            CrossAssemblyContractCache.BindStubParameters(env.Vars, _method, stub, entry);
        }
    }

    /// <summary>
    /// The members written here that a call of <paramref name="called"/> can run through a checked interface: the implementations of the
    /// member itself, and for code of another project that is given an interface's value, every member here that implements a
    /// checked interface of another project. That project's code is not seen here, so it may call any of them.
    /// </summary>
    private IEnumerable<IMethodSymbol> ImplementationsBehind(IMethodSymbol called)
    {
        var definition = called.OriginalDefinition;
        if (CrossAssemblyContractCache.IsForeign(_compilation, definition) && _heldInterfaces.CanBeGiven(definition))
        {
            return ExecutedCalls.SourceImplementationsWhere(_compilation, member => IsForeignCheckedInterface(member.ContainingType)).Select(CallGraphNode);
        }

        return CheckedInterfaces.Is(definition.ContainingType) ? ExecutedCalls.SourceImplementations(_compilation, definition).Select(CallGraphNode) : [];
    }

    private bool IsForeignCheckedInterface(INamedTypeSymbol type) =>
        CheckedInterfaces.Is(type) && CrossAssemblyContractCache.IsForeign(_compilation, type);

    private readonly HeldInterfaces _heldInterfaces;
}
