using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// Whether code of another project can be given a value of a checked interface: as an argument, in the object it is called on, or
/// inside either. A project's own code cannot run a member of a later project's type in any other way.
/// </summary>
internal sealed class HeldInterfaces(Compilation compilation)
{
    private readonly TrustContext _trust = TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false);
    private readonly Dictionary<ITypeSymbol, bool> _known = [with(SymbolEqualityComparer.Default)];

    internal bool CanBeGiven(IMethodSymbol method) =>
        !IsDotNet(method.ContainingType) && (method.TypeParameters.Length > 0 || GivenTo(method).Any(CanHold));

    private static IEnumerable<ITypeSymbol> GivenTo(IMethodSymbol method) =>
        method.Parameters.Select(p => p.Type).Concat(method.IsStatic ? [] : [method.ContainingType]);

    private bool IsDotNet(ITypeSymbol type) => _trust.Classify(type) == TrustClass.UnlistedDotNet;

    /// <summary>
    /// Whether a value of <paramref name="type"/> can have a checked interface's value in it. Private fields may be missing from what a build sees
    /// of another project, so the parameters of every member that could have set one count too.
    /// </summary>
    private bool CanHold(ITypeSymbol type)
    {
        if (_known.TryGetValue(type, out var known))
        {
            return known;
        }

        var found = false;
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>();
        pending.Push(type);
        while (pending.Count > 0 && !found)
        {
            var current = pending.Pop();
            if (!seen.Add(current)) continue;
            found = current is ITypeParameterSymbol || current.TypeKind == TypeKind.Interface && !IsDotNet(current);
            foreach (var part in PartsOf(current)) pending.Push(part);
        }

        _known[type] = found;
        return found;
    }

    private IEnumerable<ITypeSymbol> PartsOf(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return [array.ElementType];
        if (type is not INamedTypeSymbol named) return [];
        var arguments = named.TypeArguments;
        if (named.SpecialType != SpecialType.None || IsDotNet(named)) return arguments;

        var members = named.GetMembers().SelectMany(member => member switch
        {
            IFieldSymbol field => [field.Type],
            IMethodSymbol method => method.Parameters.Select(p => p.Type),
            _ => Enumerable.Empty<ITypeSymbol>(),
        });
        // A value of a class can be of one derived from it.
        var cases = ClosedFamily.CasesOf(named);
        return arguments.Concat(members).Concat(cases).Concat(named.BaseType is { } basis ? [basis] : []);
    }
}
