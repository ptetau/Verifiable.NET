using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

// #250: no proof may rely on code that was not checked. In this compilation a [Verifiable] method that cannot be
// translated is a VER101 error (CheckSelectionKernel), so the build cannot pass with one; a member the compiler wrote (a
// record's ToString, GetHashCode, Equals) is checked through the members it calls. Code of another assembly is trusted
// only when that assembly's contract metadata records it: a `Checked` entry (written by ContractMetadataGenerator for code
// its own build must check, believed only with the `CheckedBuild` entry that VerifiedBuildGenerator writes for a build
// that checked everything at full strength), or a `CompilerWritten` entry for a member the compiler wrote that runs no
// code. Missing means not trusted. The checks below run wherever the lowerer uses such code: a call (also one the
// compiler adds, as the control-flow graph shows it), a property read, a construction, an assignment through an
// accessor, and the static initialization that runs first (also of each base type).
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// Refuses (<see cref="ContractLoweringException"/>, so <c>VER101</c> at the caller) a use of <paramref name="member"/>
    /// when its code, or the static initialization of its type, was not checked (<see cref="UncheckedCodeReason(Compilation, IMethodSymbol)"/>).
    /// </summary>
    private void RequireCheckedCode(IMethodSymbol? member)
    {
        if (member is null)
        {
            return;
        }

        if (UncheckedCodeReason(_compilation, member) is { } reason)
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
    /// that type, a base type of it or a type that contains it is in another assembly that does not record its static
    /// initialization as checked: a throw there fails the use. The record is on the type (<c>T:...</c>), because metadata
    /// does not show a static constructor (Roslyn does not read <c>.cctor</c> from metadata), so a type that may have one
    /// is trusted only with it. Constructing a type runs the static constructor of each of its base types too.
    /// </summary>
    private void RequireCheckedStaticInitialization(INamedTypeSymbol? type)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<INamedTypeSymbol>();
        if (type is not null)
        {
            pending.Push(type);
        }

        while (pending.Count > 0)
        {
            var definition = pending.Pop().OriginalDefinition;
            if (!seen.Add(definition))
            {
                continue;
            }

            if (CrossAssemblyContractCache.IsForeign(_compilation, definition) && IsUserType(_compilation, definition) &&
                !CrossAssemblyContractCache.IsRecordedChecked(_compilation, definition))
            {
                var before = SymbolEqualityComparer.Default.Equals(definition, type!.OriginalDefinition)
                    ? "before it is first used"
                    : $"before '{type.Name}' is first used";
                throw new ContractLoweringException(
                    $"The static initialization of '{definition.ToDisplayString()}' (its static constructor and static field initializers, which run {before}) " +
                    UncheckedTail(definition.ContainingAssembly));
            }

            if (definition.BaseType is { } baseType)
            {
                pending.Push(baseType);
            }

            if (definition.ContainingType is { } outer)
            {
                pending.Push(outer);
            }
        }
    }

    /// <summary>
    /// Why the static initialization of <paramref name="type"/>, or of a type that contains it, cannot be relied on: it is
    /// in another assembly that does not record it as checked (#250). Null when it can. For a use that runs it without a
    /// construction here (a record's static <c>==</c>, a default value's first use).
    /// </summary>
    internal static string? UncheckedStaticInitializationReason(Compilation compilation, INamedTypeSymbol type)
    {
        for (var cur = type.OriginalDefinition; cur is not null; cur = cur.ContainingType?.OriginalDefinition)
        {
            if (CrossAssemblyContractCache.IsForeign(compilation, cur) && IsUserType(compilation, cur) &&
                !CrossAssemblyContractCache.IsRecordedChecked(compilation, cur))
            {
                return $"the static initialization of '{cur.ToDisplayString()}' (its static constructor and static field initializers, which its " +
                       $"Equals and operators run first) {UncheckedTail(cur.ContainingAssembly)}";
            }
        }

        return null;
    }

    /// <summary>
    /// A type whose code is user code: not declared in .NET (decided by its assembly's name and signing key, not by its
    /// namespace), not in the <c>Verifiable.Contracts</c> assembly (by identity), not an enum, a delegate or an interface,
    /// none of which has code of its own.
    /// </summary>
    private static bool IsUserType(Compilation compilation, INamedTypeSymbol type) =>
        !CheckedCodeRules.IsFramework(type) && !CheckedCodeRules.IsContractsAssembly(compilation, type.OriginalDefinition.ContainingAssembly) &&
        type.TypeKind is not (TypeKind.Enum or TypeKind.Delegate or TypeKind.Interface);

    private static string UncheckedTail(IAssemblySymbol assembly) =>
        (CheckedCodeRules.OtherCheckedBuildFormat(assembly) is { } format
            ? $"is code of the assembly '{assembly.Name}', which was {OtherFormatSentence(format)} "
            : $"is code of the assembly '{assembly.Name}', whose contract metadata does not record it as checked, so nothing here may rely on it: " +
              "it may throw, or give a value its type does not promise (#250). ") +
        "Code of another assembly is trusted only when its own build checked " +
        "it: make it [Verifiable] code that its build checks, and build that assembly with this version of Verifiable and its analyzers, " +
        "with no Verifiable diagnostic lowered or switched off, without VerifiableAllowWeakenedProofs, VerifiableAllowMissingZ3, VerifiableScope, " +
        "VerifiableClosedEnums or VerifiableNonDefaultImmutableArrays, and with no [VerifiableContractMetadata] or file at a generator's output path written by hand.";

    /// <summary>
    /// What the library's <c>CheckedBuild</c> entry of another checked-build format means for the caller (#306): its
    /// <c>Checked</c> entries are not believed, but the reason is that its build is not this Verifiable's, not that it
    /// records nothing.
    /// </summary>
    private static string OtherFormatSentence(string format) =>
        int.TryParse(format, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
        int.TryParse(CheckedCodeRules.CheckedBuildFormat, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var current) &&
        number > current
            ? $"built with a newer Verifiable (checked-build format {format}, this version needs {CheckedCodeRules.CheckedBuildFormat}), so none of it is believed here: update Verifiable here, or rebuild that assembly with this version. "
            : $"built with an older Verifiable (checked-build format {format}, this version needs {CheckedCodeRules.CheckedBuildFormat}), so none of it is believed here: rebuild it with this version. ";

    /// <summary>
    /// Why the code of <paramref name="member"/> cannot be relied on here, or null when it can:
    /// <list type="bullet">
    /// <item>it has no code (a built-in operator, a delegate's Invoke, a member of an enum);</item>
    /// <item>it is in .NET (the manifest decides about it elsewhere) or in <c>Verifiable.Contracts</c>, both decided by
    /// assembly identity, or it is a <c>[PureAxiom]</c>;</item>
    /// <item>in this compilation: a member written in source (code that was not checked fails the build), or a member the
    /// compiler wrote whose callees can all be relied on (<see cref="CheckedCodeRules.TryGetSynthesizedCallees"/>);</item>
    /// <item>in another assembly: it records the member as checked, or as written by the compiler with no code (never
    /// decided from <c>[CompilerGenerated]</c>, which anyone can write); a struct's implicit parameterless constructor,
    /// which metadata does not hold, zeroes the struct.</item>
    /// </list>
    /// </summary>
    internal static string? UncheckedCodeReason(Compilation compilation, IMethodSymbol member) =>
        UncheckedCodeReason(compilation, member, new HashSet<IMethodSymbol>([], SymbolEqualityComparer.Default));

    private static string? UncheckedCodeReason(Compilation compilation, IMethodSymbol member, HashSet<IMethodSymbol> visiting)
    {
        var method = (member.ReducedFrom ?? member).OriginalDefinition;
        if (method.ContainingType is not { } type)
        {
            return null;
        }

        // Before [PureAxiom] lets it through: the generator writes that attribute on template members for the project.
        if (UnprovedTemplateReason(method, type) is { } templateReason)
        {
            return templateReason;
        }

        if (NeedsNoCheck(compilation, method, type))
        {
            return null;
        }

        if (!CrossAssemblyContractCache.IsForeign(compilation, method))
        {
            return UncheckedBoundaryCodeReason(method) ?? UncheckedLocalCompilerWrittenReason(compilation, method, visiting);
        }

        // A member of a constrained struct's template is relied on through its Generated entry (#332): exempt code is
        // never recorded as Checked, and the prover models these members by their meaning.
        if (method is { MethodKind: MethodKind.Constructor, IsImplicitlyDeclared: true, Parameters.Length: 0 } && type.IsValueType ||
            CrossAssemblyContractCache.IsRecordedChecked(compilation, method) ||
            VerifiableSymbolHelpers.IsGeneratedConstrainedMember(method))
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

    /// <summary>
    /// Why <paramref name="method"/>, a member the generator writes for the constrained struct <paramref name="type"/>,
    /// cannot be relied on, or null (#332). Template code is not proved: it is relied on only as the generator's fixed
    /// template (<see cref="VerifiableSymbolHelpers.IsGeneratedConstrainedMember"/>). In this compilation, a member in the
    /// template's output whose code runs other code (an initializer of the project's part, an underlying type that is not
    /// .NET's) is not that. From another assembly, a <c>[PureAxiom]</c> member of a constrained struct (the generator writes
    /// the attribute on the template's <c>From</c> and operators) is relied on only with its <c>Generated</c> entry, which
    /// the generator withholds for the same reasons, since metadata does not tell the template's members from the project's.
    /// </summary>
    private static string? UnprovedTemplateReason(IMethodSymbol method, INamedTypeSymbol type)
    {
        if (!VerifiableSymbolHelpers.IsUnprovedTemplateMember(method))
        {
            return null;
        }

        var shown = method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat);
        if (VerifiableSymbolHelpers.GeneratedExemption(method) is { Kind: GeneratedCodeExemptions.ExemptionKind.ConstrainedStructTemplate })
        {
            var why = VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(type) ?? "it is not the generator's fixed template";
            return $"'{shown}' is code the generator writes for '{type.Name}', which is not proved, and it is not the fixed template the " +
                $"prover models by its meaning: {why} (#332). Move that code out of '{type.Name}', or wrap the value in a type of your own.";
        }

        return $"'{shown}', a [PureAxiom] member of the constrained struct '{type.Name}' that its assembly does not record as the generator's " +
               $"(Generated, #332), {UncheckedTail(method.ContainingAssembly)}";
    }

    /// <summary>
    /// A member that has no code (a built-in operator, a delegate's Invoke, a member of an enum or a delegate), or that is
    /// relied on without a check: of .NET or of <c>Verifiable.Contracts</c> (by assembly identity), or a <c>[PureAxiom]</c>.
    /// </summary>
    private static bool NeedsNoCheck(Compilation compilation, IMethodSymbol method, INamedTypeSymbol type)
    {
        if (method.MethodKind is MethodKind.BuiltinOperator or MethodKind.DelegateInvoke || type.TypeKind is TypeKind.Enum or TypeKind.Delegate)
        {
            return true;
        }

        return CheckedCodeRules.IsFramework(method) ||
            CheckedCodeRules.IsContractsAssembly(compilation, method.ContainingAssembly) ||
            VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.PureAxiomAttr);
    }

    /// <summary>
    /// Why <paramref name="method"/> of this compilation cannot be relied on because a Verifiable generator wrote it as
    /// boundary code that is not proved (<see cref="GeneratedCodeExemptions.ExemptionKind.Boundary"/>, #332): an
    /// <c>[InboundPort]</c> gate or port, an <c>[Effects]</c> dispatcher. Null for anything else. Its <c>[PureAxiom]</c>
    /// members (the effect factories) were let through before this.
    /// </summary>
    private static string? UncheckedBoundaryCodeReason(IMethodSymbol method) =>
        VerifiableSymbolHelpers.GeneratedExemption(method) is { Kind: GeneratedCodeExemptions.ExemptionKind.Boundary } exemption
            ? $"'{method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}' is boundary code that {exemption.Generator} writes, which is not " +
              "proved, so nothing here may rely on it (#332). Call it from the shell, outside [Verifiable] code, and pass verified code the values it returns."
            : null;

    /// <summary>
    /// For a member of this compilation that the compiler wrote and that runs code (a record's <c>ToString</c>,
    /// <c>PrintMembers</c>, <c>GetHashCode</c>, <c>Equals</c>, <c>Deconstruct</c>, clone): why it cannot be relied on, when a
    /// member it calls cannot be, or when what it calls cannot be named. Null for any other member: one written in source
    /// is checked where it is declared, and a constructor's base constructor is followed where it is constructed.
    /// </summary>
    private static string? UncheckedLocalCompilerWrittenReason(Compilation compilation, IMethodSymbol method, HashSet<IMethodSymbol> visiting)
    {
        if (!method.IsImplicitlyDeclared || method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ||
            CheckedCodeRules.IsTrivialCompilerWritten(method) || !visiting.Add(method))
        {
            return null;
        }

        var shown = $"'{method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}', which the compiler wrote,";
        if (!CheckedCodeRules.TryGetSynthesizedCallees(method, out var callees, out var why))
        {
            return $"{shown} cannot be relied on: {why} (#250). Write it in [Verifiable] code yourself, or seal the type.";
        }

        foreach (var callee in callees)
        {
            if (CalleeReason(compilation, callee.OriginalDefinition, visiting) is { } reason)
            {
                return $"{shown} calls {callee.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}, which cannot be relied on (#250): {reason}";
            }
        }

        return null;
    }

    /// <summary>
    /// Why <paramref name="callee"/>, called by a member the compiler wrote, cannot be relied on, or null when it can. A
    /// member written in source in this compilation is relied on when it is checked here: <c>[Verifiable]</c> with code.
    /// </summary>
    private static string? CalleeReason(Compilation compilation, IMethodSymbol callee, HashSet<IMethodSymbol> visiting)
    {
        if (CrossAssemblyContractCache.IsForeign(compilation, callee) ||
            callee.IsImplicitlyDeclared ||
            CheckedCodeRules.IsFramework(callee) ||
            VerifiableSymbolHelpers.HasAttribute(callee, VerifiableSymbolHelpers.PureAxiomAttr))
        {
            return UncheckedCodeReason(compilation, callee, visiting);
        }

        return IsCheckedHere(callee)
            ? null
            : $"'{callee.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}' is not [Verifiable] code, so it was not checked";
    }

    private static bool IsCheckedHere(IMethodSymbol method) =>
        CheckedCodeRules.IsTrivialCompilerWritten(method) ||
        !method.IsAbstract && VerifiableSymbolHelpers.GetScope(method) == VerificationScope.Verifiable && !VerifiableSymbolHelpers.IsExemptGeneratedCode(method);
}
