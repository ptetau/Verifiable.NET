using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Verifiable.Shared;

namespace Verifiable.Generators;

/// <summary>
/// The <c>Checked</c> entries (#250): which members' code this assembly's own build must check. A caller in another
/// assembly is proved as if each call returns normally with a value of the declared type, so it trusts a member of this
/// assembly only when it carries this entry; a member with none (or a library built before this entry existed) is refused.
/// </summary>
/// <remarks>
/// A generator cannot see what the analyzers decide, so the entry is written for every member the analyzer of the same
/// build checks: a <c>[Verifiable]</c> member with code. The analyzer makes a member whose code it cannot check a
/// <c>VER101</c> error (CheckSelectionKernel), so an assembly whose build passed carries the entry only for checked code.
/// A build that is not known to run the Verifiable analyzers, or may pass with checks weakened or not run, writes none
/// (<see cref="MayPassUnchecked"/>).
/// </remarks>
public sealed partial class ContractMetadataGenerator
{
    /// <summary>The entry kind; the analyzer reads it as <c>CrossAssemblyContractCache.CheckedKind</c>.</summary>
    internal const string CheckedKind = "Checked";

    private static readonly string CheckedTree = ContractJson.Write(
        new ContractJsonObject().Add("op", "const").Add("type", "bool").Add("value", "true"),
        indented: false);

    /// <summary>
    /// Whether a build with these options may pass without its analyzers checking every <c>[Verifiable]</c> member, so
    /// that it must not record any member as checked: the Verifiable analyzers are not known to run
    /// (<c>VerifiableAnalyzersReferenced</c>, which their package's build properties set, is missing; <c>RunAnalyzers</c> or
    /// <c>RunAnalyzersDuringBuild</c> is false), a proof error may be lowered to a warning
    /// (<c>VerifiableAllowWeakenedProofs</c>), or nothing is proved when Z3 is missing (<c>VerifiableAllowMissingZ3</c>).
    /// </summary>
    internal static bool MayPassUnchecked(AnalyzerConfigOptions globalOptions) =>
        !IsSet(globalOptions, "build_property.VerifiableAnalyzersReferenced", "true") ||
        IsSet(globalOptions, "build_property.RunAnalyzers", "false") ||
        IsSet(globalOptions, "build_property.RunAnalyzersDuringBuild", "false") ||
        IsSet(globalOptions, "build_property.VerifiableAllowWeakenedProofs", "true") ||
        IsSet(globalOptions, "build_property.VerifiableAllowMissingZ3", "true");

    private static bool IsSet(AnalyzerConfigOptions options, string key, string value) =>
        options.TryGetValue(key, out var raw) &&
        (string.Equals(raw.Trim(), value, System.StringComparison.OrdinalIgnoreCase) ||
         raw.Trim() == (value == "true" ? "1" : "0"));

    /// <summary>
    /// The <c>Checked</c> entries of the members of <paramref name="type"/> that other assemblies can reach: its
    /// methods, accessors, operators and constructors (also the implicit ones, whose field initializers the analyzer
    /// checks) and its static constructor. <paramref name="onlyIn"/>, when set, keeps the members declared in that tree.
    /// </summary>
    internal static ImmutableArray<ExportedEntry> CheckedEntries(INamedTypeSymbol type, bool allowInternal, SyntaxTree? onlyIn = null)
    {
        // A nested type that is not visible is still reachable through a value of it (an interface call on it, once it
        // is known to be sealed), so only the type that holds it must be visible.
        if (!IsExternallyExportable(type, allowInternal) &&
            !(type.ContainingType is { } outer && IsAccessibilityExportable(outer.DeclaredAccessibility, allowInternal) && IsExternallyExportable(outer, allowInternal)))
        {
            return ImmutableArray<ExportedEntry>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<ExportedEntry>();

        // The type itself stands for its static initialization: metadata does not show a static constructor, so a caller
        // relies on a static member or a constructor of the type only with this entry. A type with no static constructor
        // and no static initializer runs no code there, so it has the entry whether or not it is [Verifiable].
        if (InitializersChecked(type, isStatic: true) &&
            type.StaticConstructors.All(IsCheckedByThisBuild) &&
            (onlyIn is null || type.DeclaringSyntaxReferences.All(r => r.SyntaxTree == onlyIn)) &&
            type.GetDocumentationCommentId() is { Length: > 0 } typeId)
        {
            builder.Add(new ExportedEntry(typeId, CheckedKind, "true", null, 0, CheckedTree));
        }

        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
        {
            // Other assemblies reach a member they can see, an explicit interface implementation (through the interface)
            // and the static constructor (it runs before the type is first used).
            if (!IsAccessibilityExportable(method.DeclaredAccessibility, allowInternal) &&
                method.MethodKind is not (MethodKind.StaticConstructor or MethodKind.ExplicitInterfaceImplementation) ||
                !IsCheckedByThisBuild(method) ||
                onlyIn is not null && !method.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == onlyIn) ||
                method.GetDocumentationCommentId() is not { Length: > 0 } id)
            {
                continue;
            }

            builder.Add(new ExportedEntry(id, CheckedKind, "true", null, 0, CheckedTree));
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Whether the analyzer of this build checks the code of <paramref name="method"/>, so that a build that passed has
    /// checked it: a <c>[Verifiable]</c> member with code (as <c>VerifiableSymbolHelpers.GetScope</c> decides), that is
    /// not left out on purpose. A constructor that calls a constructor of another assembly without code of its own here
    /// is left out: no code of this build makes that call.
    /// </summary>
    private static bool IsCheckedByThisBuild(IMethodSymbol method)
    {
        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.Constructor or MethodKind.StaticConstructor or
                MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.UserDefinedOperator or MethodKind.Conversion or
                MethodKind.ExplicitInterfaceImplementation) ||
            method.IsAbstract || method.IsExtern || method.GetDllImportData() is not null ||
            method.IsPartialDefinition && method.PartialImplementationPart is null ||
            HasAttribute(method, TypeRefHelper.PureAxiomAttributeMetadataName) ||
            HasAttribute(method, TypeRefHelper.GeneratedRegexAttributeMetadataName) ||
            !IsVerifiedScope(method))
        {
            return false;
        }

        // A constructor runs the instance field and property initializers, which the analyzer checks only where they are
        // [Verifiable] themselves.
        if (method.MethodKind is MethodKind.Constructor && !InitializersChecked(method.ContainingType, isStatic: false))
        {
            return false;
        }

        if (method.MethodKind is MethodKind.Constructor && method.ContainingType.BaseType is { } baseType &&
            baseType.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType) &&
            !SymbolEqualityComparer.Default.Equals(baseType.ContainingAssembly, method.ContainingAssembly) &&
            !HasOwnCode(method))
        {
            return false;
        }

        return true;
    }

    /// <summary>Whether every static (or instance) field or property initializer of <paramref name="type"/> is code the analyzer checks (a constant runs no code).</summary>
    private static bool InitializersChecked(INamedTypeSymbol type, bool isStatic) =>
        type.GetMembers().Where(m => m.IsStatic == isStatic && m is IFieldSymbol { IsConst: false } or IPropertySymbol).All(member =>
            IsVerifiedScope(member) ||
            !member.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is
                Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax { Initializer: not null } or
                Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax { Initializer: not null }));

    /// <summary>A constructor written in source with a body or an initializer, which the analyzer lowers itself.</summary>
    private static bool HasOwnCode(IMethodSymbol ctor) =>
        ctor.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax);

    /// <summary>
    /// <c>VerifiableSymbolHelpers.GetScope(symbol) == VerificationScope.Verifiable</c>, written again here (the generators
    /// do not reference the analyzers). <c>UncheckedCalleeTests.GeneratorScope_AgreesWithTheAnalyzersScope</c> checks that the two agree.
    /// </summary>
    internal static bool IsVerifiedScope(ISymbol symbol)
    {
        for (var cur = symbol; cur is not null; cur = cur.ContainingSymbol)
        {
            if (cur is INamespaceSymbol or IModuleSymbol)
            {
                break;
            }

            if (HasAttribute(cur, TypeRefHelper.UnverifiableAttributeMetadataName) || HasAttribute(cur, EffectsAttributeMetadataName))
            {
                return false;
            }

            if (HasAttribute(cur, TypeRefHelper.VerifiableAttributeMetadataName))
            {
                return true;
            }

            if (HasAttribute(cur, VerifiableCandidateAttributeMetadataName) || cur is IAssemblySymbol)
            {
                return false;
            }
        }

        for (var cur = symbol; cur is not null and not INamespaceSymbol and not IModuleSymbol and not IAssemblySymbol; cur = cur.ContainingSymbol)
        {
            if (HasAttribute(cur, GeneratedCodeAttributeMetadataName))
            {
                return false;
            }
        }

        return symbol.ContainingAssembly is { } asm && HasAttribute(asm, TypeRefHelper.VerifiableAttributeMetadataName);
    }

    private const string EffectsAttributeMetadataName = "Verifiable.Contracts.EffectsAttribute";
    private const string VerifiableCandidateAttributeMetadataName = "Verifiable.Contracts.VerifiableCandidateAttribute";
    private const string GeneratedCodeAttributeMetadataName = "System.CodeDom.Compiler.GeneratedCodeAttribute";

    /// <summary>Drops the <c>Checked</c> entries from <paramref name="entries"/> when the build may pass unchecked.</summary>
    private static IEnumerable<ExportedEntry> WithoutCheckedWhen(bool mayPassUnchecked, IEnumerable<ExportedEntry> entries) =>
        mayPassUnchecked ? entries.Where(static e => e.Kind != CheckedKind) : entries;
}
