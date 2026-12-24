using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Verifiable.Shared;

/// <summary>
/// One answer to "can the prover rely on this code?" (#363). It reproduces what the callers decide today, so the old
/// predicates and this one agree on every symbol of <c>TrustClassifierTests</c>, except where the old ones disagree with
/// each other: there it follows <c>IsTrustedPureMethod</c> and the scope (an abstract <c>[Verifiable]</c> member, a partial
/// definition without its implementation and exempt generator output are <see cref="TrustClass.ProvedHere"/>), and the
/// test pins each difference.
/// </summary>
internal static class TrustClassifier
{
    private const string Verifiable = "Verifiable.Contracts.VerifiableAttribute";
    private const string Unverifiable = "Verifiable.Contracts.UnverifiableAttribute";
    private const string Candidate = "Verifiable.Contracts.VerifiableCandidateAttribute";
    private const string Effects = "Verifiable.Contracts.EffectsAttribute";
    private const string PureAxiom = "Verifiable.Contracts.PureAxiomAttribute";
    private const string GeneratedCode = "System.CodeDom.Compiler.GeneratedCodeAttribute";

    public static TrustClass Classify(ISymbol member, TrustContext ctx)
    {
        var resolved = Resolve(member);
        var method = resolved as IMethodSymbol;
        if (method is not null && ctx.IsUnprovedTemplate(method))
        {
            return TrustClass.Unproved;
        }

        if (IsAxiom(member, resolved))
        {
            return TrustClass.Axiom;
        }

        if (resolved is null || Has(resolved, Unverifiable))
        {
            return TrustClass.Unproved;
        }

        if (method is not null && ClassifyByMeaning(method, ctx) is { } known)
        {
            return known;
        }

        return SymbolEqualityComparer.Default.Equals(resolved.ContainingAssembly, ctx.Assembly)
            ? ClassifyHere(resolved)
            : ClassifyElsewhere(resolved, ctx);
    }

    /// <summary><c>[PureAxiom]</c> on the member as written (a property) or on the one that runs (its getter).</summary>
    private static bool IsAxiom(ISymbol member, ISymbol? resolved) => Has(member, PureAxiom) || resolved is not null && Has(resolved, PureAxiom);

    /// <summary>A member the prover knows without reading its code: modelled, or one the compiler wrote that runs no code. Null when neither.</summary>
    private static TrustClass? ClassifyByMeaning(IMethodSymbol method, TrustContext ctx)
    {
        if (ctx.IsModelled(method))
        {
            return TrustClass.ModelledFramework;
        }

        if (!CheckedCodeRules.IsTrivialCompilerWritten(method))
        {
            return null;
        }

        return InVerifiableScope(method) ? TrustClass.ProvedHere : TrustClass.CompilerWritten;
    }

    /// <summary>A member of this assembly: proved when it is in <c>[Verifiable]</c> scope and has a body to check.</summary>
    private static TrustClass ClassifyHere(ISymbol resolved)
    {
        if (!InVerifiableScope(resolved))
        {
            return TrustClass.Unproved;
        }

        return resolved is IMethodSymbol method && HasNoBody(method) ? TrustClass.NoBody : TrustClass.ProvedHere;
    }

    private static bool HasNoBody(IMethodSymbol method) =>
        method.IsAbstract || IsNative(method) || method.IsPartialDefinition && method.PartialImplementationPart is null;

    private static bool IsNative(IMethodSymbol method) => method.IsExtern || method.GetDllImportData() is not null;

    /// <summary>A member of another assembly: proved only when that assembly records it as checked. An unmodelled .NET member never is.</summary>
    private static TrustClass ClassifyElsewhere(ISymbol resolved, TrustContext ctx)
    {
        if (CheckedCodeRules.IsFramework(resolved))
        {
            return TrustClass.UnlistedDotNet;
        }

        if (resolved.ContainingAssembly is not { } assembly)
        {
            return TrustClass.Unproved;
        }

        var id = resolved.OriginalDefinition.GetDocumentationCommentId();
        if (id is { Length: > 0 } && ctx.IsRecorded(assembly, id))
        {
            return TrustClass.ProvedElsewhere;
        }

        return InVerifiableScope(resolved) ? TrustClass.Unrecorded : TrustClass.Unproved;
    }

    /// <summary>
    /// The symbol whose code runs for <paramref name="member"/>: a property is its getter (its setter if it has none), so
    /// that an accessor's own <c>[Unverifiable]</c> counts; a partial definition is its implementation; a reduced extension
    /// or constructed member is its definition. An <see langword="override"/> or a <see langword="new"/> member is itself: the member written.
    /// <see langword="null"/> when there is nothing to run (a property with no accessor).
    /// </summary>
    public static ISymbol? Resolve(ISymbol member)
    {
        switch (member.OriginalDefinition)
        {
            case IPropertySymbol property:
                return (property.GetMethod ?? property.SetMethod)?.OriginalDefinition;
            case IMethodSymbol method:
                method = method.ReducedFrom ?? method;
                return method.OriginalDefinition.PartialImplementationPart?.OriginalDefinition ?? method.OriginalDefinition;
            default:
                return member.OriginalDefinition;
        }
    }

    /// <summary>
    /// The class of a call whose callee is open (a virtual, abstract or interface member, <paramref name="exactReceiver"/>
    /// false): the weakest class of the member and of every member of the assembly that overrides or implements it. An
    /// abstract member that has implementations never runs, so its own lack of a body does not count.
    /// </summary>
    public static TrustClass ClassifyDispatch(IMethodSymbol member, bool exactReceiver, TrustContext ctx)
    {
        var weakest = Classify(member, ctx);
        var definition = member.OriginalDefinition;
        if (exactReceiver || !IsOpen(definition))
        {
            return weakest;
        }

        var implementations = Implementations(ctx.Assembly.GlobalNamespace, definition).ToList();
        if (weakest == TrustClass.NoBody && definition.IsAbstract && implementations.Count > 0)
        {
            weakest = TrustClass.ProvedHere;
        }

        foreach (var implementation in implementations)
        {
            var found = Classify(implementation, ctx);
            weakest = Rank(found) > Rank(weakest) ? found : weakest;
        }

        return weakest;
    }

    private static bool IsOpen(IMethodSymbol definition) =>
        definition.IsVirtual || definition.IsAbstract || definition.IsOverride || IsInterfaceMember(definition);

    private static bool IsInterfaceMember(IMethodSymbol definition) => definition.ContainingType?.TypeKind == TypeKind.Interface;

    private static int Rank(TrustClass trust) => trust switch
    {
        TrustClass.ProvedHere => 0,
        TrustClass.CompilerWritten => 1,
        TrustClass.ProvedElsewhere => 2,
        TrustClass.ModelledFramework => 3,
        TrustClass.Axiom => 4,
        TrustClass.Unrecorded => 5,
        TrustClass.NoBody => 6,
        TrustClass.UnlistedDotNet => 7,
        TrustClass.Unproved => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(trust)),
    };

    private static IEnumerable<IMethodSymbol> Implementations(INamespaceSymbol scope, IMethodSymbol target)
    {
        foreach (var type in scope.GetTypeMembers().SelectMany(AllTypes))
        {
            foreach (var candidate in type.GetMembers().OfType<IMethodSymbol>().Where(c => Overrides(c, target)))
            {
                yield return candidate;
            }

            if (ImplementationIn(type, target) is { } implementation)
            {
                yield return implementation;
            }
        }

        foreach (var nested in scope.GetNamespaceMembers().SelectMany(n => Implementations(n, target)))
        {
            yield return nested;
        }
    }

    /// <summary>What <paramref name="type"/> runs for the interface member <paramref name="target"/>, declared by it or inherited from a base class (as <c>ExecutedCalls.ImplementedMembers</c> asks the compiler).</summary>
    private static IMethodSymbol? ImplementationIn(INamedTypeSymbol type, IMethodSymbol target)
    {
        if (!IsInterfaceMember(target) || type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface))
        {
            return null;
        }

        var contained = type.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, target.ContainingType));
        var member = contained?.GetMembers(target.Name).OfType<IMethodSymbol>().FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, target));
        return member is null ? null : type.FindImplementationForInterfaceMember(member) as IMethodSymbol;
    }

    private static IEnumerable<INamedTypeSymbol> AllTypes(INamedTypeSymbol type) =>
        type.GetTypeMembers().SelectMany(AllTypes).Prepend(type);

    private static bool Overrides(IMethodSymbol candidate, IMethodSymbol target)
    {
        for (var cur = candidate.OverriddenMethod; cur is not null; cur = cur.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, target))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary><c>[Verifiable]</c> by the nearest scope attribute up the chain, else by the assembly (not for <c>[GeneratedCode]</c>): <c>VerifiableSymbolHelpers.GetScope</c> in one question.</summary>
    private static bool InVerifiableScope(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol; cur = cur.ContainingSymbol)
        {
            if (Has(cur, Unverifiable) || Has(cur, Effects))
            {
                return false;
            }

            if (Has(cur, Verifiable))
            {
                return true;
            }

            if (Has(cur, Candidate))
            {
                return false;
            }
        }

        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol and not IAssemblySymbol; cur = cur.ContainingSymbol)
        {
            if (Has(cur, GeneratedCode))
            {
                return false;
            }
        }

        return symbol.ContainingAssembly is { } assembly && Has(assembly, Verifiable);
    }

    /// <summary>A <c>Verifiable.Contracts</c> attribute counts only when that assembly declares it (#250); <c>[GeneratedCode]</c> is .NET's.</summary>
    private static bool Has(ISymbol symbol, string metadataName) =>
        symbol.GetAttributes().Any(a => a.AttributeClass is { } c && string.Equals(c.ToDisplayString(), metadataName, StringComparison.Ordinal) &&
            (!metadataName.StartsWith("Verifiable.Contracts.", StringComparison.Ordinal) || CheckedCodeRules.IsContracts(c)));
}
