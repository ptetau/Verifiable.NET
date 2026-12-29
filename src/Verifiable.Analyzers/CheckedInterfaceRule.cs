using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// The gatekeeper's rule on interfaces marked <c>[Verifiable]</c> (decision 0019): <c>VER006</c> where a type lists one and does
/// not prove it, in code that is not marked too, and where the interface is one the prover cannot follow.
/// </summary>
internal static class CheckedInterfaceRule
{
    /// <summary>The kind of <c>VER006</c> this rule reports.</summary>
    internal const string FixKind = "VER006_CheckedInterface";

    internal static void Register(AnalysisContext context) => context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);

    private static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind == TypeKind.Interface && VerifiableSymbolHelpers.HasAttribute(type, VerifiableSymbolHelpers.VerifiableAttr) &&
            CheckedInterfaces.NotSupportedReason(type) is { } reason)
        {
            Report(context, type, type, type, $"The interface `{type.Name}` cannot be `[Verifiable]`: {reason}.",
                "Remove `[Verifiable]` from it and use it in code that is not verified, or change that member.");
        }

        foreach (var contract in CheckedInterfaces.ListedBy(type))
        {
            Check(context, type, contract);
        }
    }

    private static void Check(SymbolAnalysisContext context, INamedTypeSymbol type, INamedTypeSymbol contract)
    {
        if (VerifiableSymbolHelpers.GetScope(type) != VerificationScope.Verifiable)
        {
            Report(context, type, type, contract, $"`{type.Name}` implements `{contract.Name}`, which is `[Verifiable]`, but `{type.Name}` is not.",
                $"Mark `{type.Name}` `[Verifiable]`, so that it is proved to keep the rules of `{contract.Name}`, or do not implement `{contract.Name}`.");
            return;
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            return;
        }

        foreach (var member in CheckedInterfaces.Members(contract))
        {
            if (type.FindImplementationForInterfaceMember(member) is IMethodSymbol implementation &&
                Problem(context.Compilation, implementation, member) is var (says, fix))
            {
                var at = SymbolEqualityComparer.Default.Equals(implementation.ContainingType, type) ? implementation : (ISymbol)type;
                Report(context, at, type, contract, says, fix);
            }
        }
    }

    private static (string Says, string Fix)? Problem(Compilation compilation, IMethodSymbol implementation, IMethodSymbol member)
    {
        var contract = member.ContainingType;
        var (name, promised) = ($"{implementation.ContainingType.Name}.{Shown(implementation)}", $"{contract.Name}.{Shown(member)}");
        // The interface's own default method is proved where the interface is.
        if (SymbolEqualityComparer.Default.Equals(implementation, member))
        {
            return null;
        }

        if (!implementation.ContainingType.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default))
        {
            return ($"`{name}` stands for `{promised}`, but `{implementation.ContainingType.Name}` does not implement `{contract.Name}`, so it was not proved to keep its rules.",
                $"List `{contract.Name}` on `{implementation.ContainingType.Name}`, or write the member again on the type that lists `{contract.Name}`.");
        }

        if (!IsProvedAsWritten(compilation, implementation))
        {
            return ($"`{name}` implements `{promised}`, which is `[Verifiable]`, but nothing proves `{name}`.",
                "Write the member in `[Verifiable]` code, without `[Unverifiable]` or `[PureAxiom]`.");
        }

        if (CrossAssemblyContractCache.TryGetUnreadRule(compilation, member, out var unread))
        {
            return ($"`{name}` implements `{promised}` of another project, and one of its rules cannot be read here: {unread}.",
                $"Rewrite that rule where `{contract.Name}` is declared, with public members only, and build it again.");
        }

        if (CheckedInterfaces.DifferenceInDeclaration(member, implementation) is { } difference)
        {
            return ($"`{name}` implements `{promised}`, but {difference} is not declared the same way.",
                "Use the same types, the same `?` and the same attributes on both, as a caller through the interface goes by what the interface says.");
        }

        return HasNoCode(implementation) && CfgSsaLowerer.HasContract(compilation, member)
            ? ($"`{name}` implements `{promised}`, which states a rule, but it only gives back what it stores, so nothing proves the rule.",
                $"Implement it with code: `{implementation.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} {promised} => ...;`, and give the type an `[Invariant]` that says why the rule holds.")
            : null;
    }

    /// <summary>Whether the prover goes over the member's code: not a trusted one, nor one that the compiler or a generator wrote.</summary>
    private static bool IsProvedAsWritten(Compilation compilation, IMethodSymbol implementation)
    {
        if (VerifiableSymbolHelpers.HasAttribute(implementation.AssociatedSymbol ?? implementation, VerifiableSymbolHelpers.PureAxiomAttr)) return false;

        var writtenByATool = VerifiableSymbolHelpers.IsExemptGeneratedCode(implementation) ||
            VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(implementation, out _, out _) ||
            implementation.IsImplicitlyDeclared && implementation.MethodKind != MethodKind.PropertyGet;
        return !writtenByATool && CfgSsaLowerer.UncheckedCodeReason(compilation, implementation) is null;
    }

    /// <summary>A getter with no code: of <c>int X { get; }</c>, or of a record's parameter. Nothing goes over what it gives.</summary>
    private static bool HasNoCode(IMethodSymbol implementation) =>
        implementation.MethodKind == MethodKind.PropertyGet && !implementation.IsAbstract &&
        implementation.AssociatedSymbol is IPropertySymbol property &&
        property.ContainingType.GetMembers().OfType<IFieldSymbol>().Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));

    private static string Shown(IMethodSymbol method) => method.AssociatedSymbol?.Name ?? method.Name;

    private static void Report(SymbolAnalysisContext context, ISymbol at, INamedTypeSymbol type, INamedTypeSymbol contract, string says, string fix)
    {
        var location = at.Locations.Concat(type.Locations).FirstOrDefault(l => l.IsInSource) ?? Location.None;
        context.ReportDiagnostic(VerifiableDescriptors.CreateScoped(
            VerifiableDescriptors.UnverifiedCallOrDynamic,
            location,
            isCandidate: false,
            ImmutableDictionary<string, string?>.Empty.Add("FixKind", FixKind),
            contract.Name,
            says,
            fix));
    }

    /// <summary>The message: <paramref name="args"/> holds the interface, what is wrong and what to do.</summary>
    internal static string Format(Location location, object?[] args) =>
        ElmDiagnosticFormatter.Format(
            "INTERFACE WITHOUT A PROOF",
            location,
            args[1]?.ToString() ?? string.Empty,
            spirit: "Verified code that calls a `[Verifiable]` interface relies on its rules, whichever type the value has. So every type that implements it must be proved.",
            fixHint: args[2]?.ToString());
}
