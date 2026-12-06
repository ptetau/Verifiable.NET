using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Analyzers.Smt;

// #250: no proof may rely on code that was not checked. In this compilation a [Verifiable] method that cannot be
// translated is a VER101 error (CheckSelectionKernel), so the build cannot pass with one. Code of another assembly is
// trusted only when that assembly's contract metadata records it as checked (a `Checked` entry, written by
// ContractMetadataGenerator for code its own build must check); missing means not trusted. The checks below run
// wherever the lowerer uses such code: a call (also one the compiler adds, as the control-flow graph shows it), a
// property read, a construction, an assignment through an accessor, and the static constructor that runs first.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// Refuses (<see cref="ContractLoweringException"/>, so <c>VER101</c> at the caller) a use of <paramref name="member"/>
    /// when its code, or the static constructor of its type, is in another assembly that does not record it as checked.
    /// </summary>
    private void RequireCheckedCode(IMethodSymbol? member)
    {
        if (member is null)
        {
            return;
        }

        if (UncheckedForeignCodeReason(_compilation, member) is { } reason)
        {
            throw new ContractLoweringException(reason);
        }

        // A static member or a constructor runs the type's static constructor first; an instance member of a value in
        // hand does not (the value was built, or is a default struct, whose type need not be initialized).
        if (member.IsStatic || member.MethodKind == MethodKind.Constructor)
        {
            RequireCheckedStaticInitialization(member.ContainingType);
        }
    }

    /// <summary>
    /// Refuses a use of a static member of <paramref name="type"/> (or of anything that runs its static constructor) when
    /// that type is in another assembly that does not record its static initialization as checked: a throw there fails the
    /// use. The record is on the type (<c>T:...</c>), because metadata does not show a static constructor (Roslyn does not
    /// read <c>.cctor</c> from metadata), so a type that may have one is trusted only with it.
    /// </summary>
    private void RequireCheckedStaticInitialization(INamedTypeSymbol? type)
    {
        for (var cur = type; cur is not null; cur = cur.ContainingType)
        {
            var definition = cur.OriginalDefinition;
            if (CrossAssemblyContractCache.IsForeign(_compilation, definition) && IsUserType(definition) &&
                !CrossAssemblyContractCache.IsRecordedChecked(_compilation, definition))
            {
                throw new ContractLoweringException(
                    $"The static initialization of '{definition.ToDisplayString()}' (its static constructor and static field initializers, which run before it is first used) " +
                    UncheckedTail(definition.ContainingAssembly));
            }
        }
    }

    /// <summary>A type whose code is user code: not a framework type, not one of <c>Verifiable.Contracts</c>, not a generated constrained type.</summary>
    private static bool IsUserType(INamedTypeSymbol type) =>
        !VerifiableSymbolHelpers.IsFrameworkNamespace(type) && !IsInContractsNamespace(type) && !VerifiableSymbolHelpers.IsConstrainedStruct(type) &&
        type.TypeKind is not (TypeKind.Enum or TypeKind.Delegate or TypeKind.Interface);

    private static string UncheckedTail(IAssemblySymbol assembly) =>
        $"is code of the assembly '{assembly.Name}', whose contract metadata does not record it as checked, so nothing here may rely on it: " +
        "it may throw, or give a value its type does not promise (#250). Code of another assembly is trusted only when its own build checked " +
        "it: make it [Verifiable] code that its build checks, and build that assembly with this version of Verifiable and its analyzers, " +
        "without VerifiableAllowWeakenedProofs or VerifiableAllowMissingZ3.";

    /// <summary>
    /// Why the code of <paramref name="member"/> cannot be relied on here, or null when it can: it is in this compilation
    /// (where code that was not checked fails the build), it is not user code (a framework member, which the manifest
    /// decides; <c>Verifiable.Contracts</c>; a generated constrained type; a <c>[PureAxiom]</c>; a member the compiler
    /// wrote, other than a constructor, which runs field initializers), or its assembly records it as checked.
    /// </summary>
    internal static string? UncheckedForeignCodeReason(Compilation compilation, IMethodSymbol member)
    {
        var method = (member.ReducedFrom ?? member).OriginalDefinition;
        if (!CrossAssemblyContractCache.IsForeign(compilation, method) || method.ContainingType is not { } type ||
            method.MethodKind is MethodKind.BuiltinOperator or MethodKind.DelegateInvoke ||
            // A user interface's member is in: what a call through it runs is code of that assembly. A framework
            // interface's member is the manifest's to decide, like any framework member.
            !IsUserType(type) && !(type.TypeKind == TypeKind.Interface && !VerifiableSymbolHelpers.IsFrameworkNamespace(type) && !IsInContractsNamespace(type)) ||
            VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr) ||
            method.MethodKind is not (MethodKind.Constructor or MethodKind.StaticConstructor) && IsCompilerWritten(method) ||
            // A struct's parameterless constructor that nobody wrote zeroes the struct: no code runs.
            method is { MethodKind: MethodKind.Constructor, Parameters.Length: 0 } && type.IsValueType && IsCompilerWritten(method) ||
            CrossAssemblyContractCache.IsRecordedChecked(compilation, method))
        {
            return null;
        }

        var shown = method.MethodKind switch
        {
            MethodKind.Constructor => $"the constructor '{method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}'",
            _ => $"'{method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}'",
        };
        return $"{char.ToUpperInvariant(shown[0])}{shown.Substring(1)} {UncheckedTail(method.ContainingAssembly)}";
    }

    private static bool IsInContractsNamespace(INamedTypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns == "Verifiable.Contracts" || ns.StartsWith("Verifiable.Contracts.", StringComparison.Ordinal);
    }

    /// <summary>
    /// A member the compiler wrote, not its author: implicitly declared (in source), marked <c>[CompilerGenerated]</c>
    /// (in metadata: a record's members, an auto-property's accessors), or an accessor of an auto-property in source.
    /// </summary>
    private static bool IsCompilerWritten(IMethodSymbol method) =>
        method.IsImplicitlyDeclared ||
        method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.CompilerGeneratedAttribute") ||
        method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet && method.DeclaringSyntaxReferences.Length > 0 &&
        method.DeclaringSyntaxReferences.All(r => r.GetSyntax() is AccessorDeclarationSyntax { Body: null, ExpressionBody: null });
}
