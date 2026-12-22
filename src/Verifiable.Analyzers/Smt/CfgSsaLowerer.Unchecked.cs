using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

// #250: no proof may rely on code that was not checked. In this compilation a [Verifiable] method that cannot be
// translated is a VER101 error (CheckSelectionKernel), so the build cannot pass with one; a member the compiler wrote (a
// record's ToString, GetHashCode, Equals) is checked through the members it calls. Code of another assembly is trusted
// only when that assembly's contract metadata records it: a `Checked` entry (written by ContractMetadataGenerator for code
// its own build must check, believed only with the `CheckedBuild` entry that VerifiedBuildGenerator writes for a build
// that checked everything at full strength), or a `CompilerWritten` entry for a member the compiler wrote that runs no
// code. Missing means not trusted. In this compilation the same holds without the gatekeeper's help (#315): a member
// written in source is relied on only when it is checked here ([Verifiable] code, a [PureAxiom], a member a Verifiable
// generator wrote), since a call the compiler adds (a constructor, a Dispose, a ToString, an accessor) is one the
// gatekeeper may never see. The checks below run wherever the lowerer uses such code: a call (also one the compiler adds,
// as the control-flow graph shows it), a property read, a construction, an assignment through an accessor, and the
// static initialization that runs first (also of each base type).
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
            // Checking the member would not help a call that is refused for its dispatch, so that is the reason to give.
            RefuseStaticDispatch(member);
            throw new ContractLoweringException(reason);
        }

        if (RunsStaticInitializationFirst(member))
        {
            RequireCheckedStaticInitialization(member.ContainingType);
        }

        RefuseStaticDispatch(member);
    }

    /// <summary>
    /// Refuses a static virtual or static abstract interface member (#411). C# calls one only through a type parameter, so
    /// the member that runs is the type argument's, which nothing here checked: the rule of an instance call on a value of
    /// a type parameter (<see cref="ResolveVirtualCallTarget"/>), whatever the interface member is marked with.
    /// </summary>
    private static void RefuseStaticDispatch(IMethodSymbol member)
    {
        if (!member.IsStatic || !(member.IsVirtual || member.IsAbstract))
        {
            return;
        }

        var kind = member.IsAbstract ? "abstract" : "virtual";
        var name = member.AssociatedSymbol?.Name ?? member.Name;
        throw new ContractLoweringException(
            $"Call to the static {kind} member '{member.ContainingType.Name}.{name}' through a type parameter cannot be verified: " +
            "any type may supply its own version, which may throw or give another value. Pass the value in, or call the member on a named checked type.");
    }

    /// <summary>
    /// Whether a call of <paramref name="member"/> can run the static initialization of the type that declares it first: a
    /// static member or a constructor does, and so does an instance member an interface implements (#410), since the object
    /// it is called on never ran the interface's. An instance member of a class or struct does not (the value was built, or
    /// is a default struct, whose type need not be initialized). An abstract member never does, static or not: it has no
    /// body, and the code that runs is the implementer's. An instance member of a C# 14 extension block does (#412): it is a
    /// static method of the block's static class.
    /// </summary>
    private static bool RunsStaticInitializationFirst(IMethodSymbol member) =>
        !member.IsAbstract &&
        (member.IsStatic || member.MethodKind == MethodKind.Constructor || RunsItForEveryMember(member.ContainingType));

    /// <summary>A type whose instance members run its static initialization too: an interface, or an extension block's class.</summary>
    private static bool RunsItForEveryMember(INamedTypeSymbol? type) =>
        type?.TypeKind == TypeKind.Interface || IsExtensionBlock(type);

    /// <summary>A C# 14 extension block, by name: the Roslyn this builds against predates <c>TypeKind.Extension</c>.</summary>
    private static bool IsExtensionBlock(INamedTypeSymbol? type) =>
        type is not null && string.Equals(type.TypeKind.ToString(), "Extension", StringComparison.Ordinal);

    /// <summary>
    /// A call of a static member or a constructor from anywhere first runs the static initialization of its type: when
    /// nothing checked it, the method being proved can throw before its first line, whatever its body proves (#315).
    /// </summary>
    private void RequireCheckedStaticInitializationOnEntry()
    {
        if (RunsStaticInitializationFirst(_method) && _method.MethodKind != MethodKind.StaticConstructor)
        {
            RequireCheckedStaticInitialization(_method.ContainingType);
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
        // An extension block has no static initialization of its own: its static class's is what runs.
        if (IsExtensionBlock(type))
        {
            type = type!.ContainingType;
        }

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

            if (StaticInitializationRefusal(definition, type!) is { } refusal)
            {
                throw new ContractLoweringException(refusal);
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
    /// Why the static initialization of <paramref name="definition"/> (<paramref name="used"/> itself, or a base or containing
    /// type of it) cannot be relied on, or null when it can: of this compilation, when it is not checked
    /// (<see cref="UncheckedLocalStaticInitializationReason"/>); of another assembly, when that assembly does not record it.
    /// </summary>
    private string? StaticInitializationRefusal(INamedTypeSymbol definition, INamedTypeSymbol used)
    {
        if (!IsUserType(_compilation, definition))
        {
            return null;
        }

        var isUsedType = SymbolEqualityComparer.Default.Equals(definition, used.OriginalDefinition);
        if (!CrossAssemblyContractCache.IsForeign(_compilation, definition))
        {
            if (UncheckedLocalStaticInitializationReason(_compilation, definition) is not { } localReason)
            {
                return ProveStaticInitialization(definition, used);
            }

            var first = isUsedType ? "" : $" (it runs before '{used.Name}' is first used)";
            return $"{localReason}{first}.";
        }

        if (CrossAssemblyContractCache.IsRecordedChecked(_compilation, definition))
        {
            return null;
        }

        var before = isUsedType ? "before it is first used" : $"before '{used.Name}' is first used";
        return $"The static initialization of '{definition.ToDisplayString()}' (its static constructor and static field initializers, which run {before}) " +
               UncheckedTail(definition.ContainingAssembly);
    }

    /// <summary>
    /// <c>new Regex(pattern[, options])</c> with constants the regex model supports, met while proving the static
    /// initialization of a type that is not <c>[Verifiable]</c> (the only place it is allowed, see
    /// <see cref="StaticInitialization.IsConstantRegex"/>): .NET builds it without throwing, as the gate of the manifest's
    /// <c>Regex.IsMatch(string, string)</c> relies on too, and its value is not known here (<c>Field.IsMatch(s)</c> reads
    /// the pattern from the field's declaration).
    /// </summary>
    private bool TryLowerStaticInitializationRegex(IObjectCreationOperation creation, out SmtTypedTerm regex)
    {
        regex = default!;
        if (_initializing.IsEmpty || creation.Type is not { } type || !IsModelledConstantRegex(creation))
        {
            return false;
        }

        regex = BindSsaValue("rx", new SmtTypedTerm(_types.GetDefaultTerm(type), type), isFreshFreeSymbol: true);
        return true;
    }

    private static bool IsModelledConstantRegex(IObjectCreationOperation creation)
    {
        var options = RegexModel.OptNone;
        if (!StaticInitialization.IsConstantRegex(creation) || ExtractConstantStringArg(ArgumentFor(creation.Arguments, 0).Value) is not { } pattern)
        {
            return false;
        }

        return (creation.Arguments.Length == 1 || TryGetConstantInt(ArgumentFor(creation.Arguments, 1).Value, out options)) &&
               RegexModel.TryTranslate(pattern, options, out _, out _);
    }

    /// <summary>The site of the operation being lowered, where a use of a type runs its static initialization.</summary>
    private SyntaxNode? _site;

    /// <summary>
    /// The types whose static initialization is being lowered (#350), outermost first: this lowerer proves the static
    /// initialization of the last of them, for the method that relies on it.
    /// </summary>
    private ImmutableList<INamedTypeSymbol> _initializing = ImmutableList<INamedTypeSymbol>.Empty;

    /// <summary>The types whose static initialization this method's goals already include.</summary>
    private readonly HashSet<INamedTypeSymbol> _staticInitializationIncluded = new(SymbolEqualityComparer.Default);

    /// <summary>
    /// Proves the static initialization of <paramref name="definition"/>, a type of this compilation whose static
    /// initialization only computes values (<see cref="StaticInitialization.RunsUncheckedCode"/>) but is not all
    /// <c>[Verifiable]</c> (#350). That code can still throw: a division by zero, an argument a .NET member does not accept
    /// (<c>"ab".Substring(5)</c>), a dereference of null, an overflow in a checked context. Each static initializer and
    /// static constructor body nothing proved is lowered as a <c>[Verifiable]</c> type's is (with its static constructor
    /// as the method), and its goals become goals of this method, reported where this method relies on it. Code the
    /// lowering refuses is a refusal here, returned as the reason. Null when nothing is left to prove here.
    /// </summary>
    private string? ProveStaticInitialization(INamedTypeSymbol definition, INamedTypeSymbol used)
    {
        if (_initializing.Contains(definition, SymbolEqualityComparer.Default))
        {
            // Its own static members, used while it is being initialized, do not run it again. A type whose initialization
            // is already running further out is used before it is done: its static fields may still hold their defaults.
            return SymbolEqualityComparer.Default.Equals(definition, _initializing[_initializing.Count - 1])
                ? null
                : $"The static initialization of '{definition.ToDisplayString()}' uses '{_initializing[_initializing.Count - 1].ToDisplayString()}', whose own " +
                  $"static initialization uses '{definition.ToDisplayString()}' while it is still running, so it may read static fields before they are set. " +
                  "Break the cycle, or make the types [Verifiable].";
        }

        if (VerifiableSymbolHelpers.IsConstrainedStruct(definition) || VerifiableSymbolHelpers.IsExemptGeneratedCode(definition) ||
            !_staticInitializationIncluded.Add(definition))
        {
            return null;
        }

        var cctor = definition.StaticConstructors.FirstOrDefault();
        var site = _site?.GetLocation() ?? _method.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
        foreach (var (member, code) in StaticInitialization.Code(definition))
        {
            if (VerifiableSymbolHelpers.IsProved(member))
            {
                continue; // proved where it is declared
            }

            if (cctor is null || !_compilation.ContainsSyntaxTree(code.SyntaxTree) ||
                _compilation.GetSemanticModel(code.SyntaxTree).GetOperation(code) is not { } operation ||
                StaticInitializationGraph(operation) is not { } graph)
            {
                return $"The static initialization of '{definition.ToDisplayString()}' (its static constructor and static field initializers) is not " +
                       $"[Verifiable] code and could not be checked here, so nothing may rely on it: it may throw. Make {Verified(definition)} [Verifiable].";
            }

            var lowerer = new CfgSsaLowerer(_compilation, cctor, closedEnums: _closedEnums, nonDefaultImmutableArrays: _nonDefaultImmutableArrays)
            {
                _initializing = _initializing.Add(definition),
            };
            var outcome = lowerer.Lower(graph, [operation]);
            if (outcome.Errors.Count > 0)
            {
                return $"The static initialization of '{definition.ToDisplayString()}' is not [Verifiable] code, and checking it failed at '{code}': " +
                       $"{outcome.Errors[0].Error} Nothing may rely on it, since it may throw. Make {Verified(definition)} [Verifiable], or initialize it with constants.";
            }

            var before = SymbolEqualityComparer.Default.Equals(definition, used.OriginalDefinition) ? "before it is first used" : $"before '{used.Name}' is first used";
            foreach (var goal in outcome.Obligations)
            {
                _obligations.Add(goal with
                {
                    Location = site,
                    ContractText = $"{goal.ContractText} (in the static initialization of '{definition.Name}', which runs {before})",
                    ContractLocation = goal.Location,
                    ContractLocationLabel = $"The static initialization of `{definition.Name}` (not `[Verifiable]`) runs this:",
                    OfStaticInitialization = true,
                });
            }
        }

        return null;
    }

    /// <summary>The control-flow graph of one static initializer or static constructor body, or null for any other operation.</summary>
    private static ControlFlowGraph? StaticInitializationGraph(IOperation operation) => operation switch
    {
        IFieldInitializerOperation field => ControlFlowGraph.Create(field),
        IPropertyInitializerOperation property => ControlFlowGraph.Create(property),
        IConstructorBodyOperation body => ControlFlowGraph.Create(body),
        _ => null,
    };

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
    /// Why the static initialization of <paramref name="type"/>, a type of this compilation, cannot be relied on (#315): its
    /// static constructor or a static field or property initializer is not <c>[Verifiable]</c> (so nothing proved it) and does
    /// more than compute values from constants (<see cref="StaticInitialization.RunsUncheckedCode"/>, the gatekeeper's rule
    /// for a static read). Null when it can: all of it is <c>[Verifiable]</c>, or the type is a constrained struct or the
    /// output of a Verifiable generator.
    /// </summary>
    internal static string? UncheckedLocalStaticInitializationReason(Compilation compilation, INamedTypeSymbol type)
    {
        if (VerifiableSymbolHelpers.IsConstrainedStruct(type) || VerifiableSymbolHelpers.IsExemptGeneratedCode(type))
        {
            return null;
        }

        var notChecked = StaticInitialization.Code(type).Any(c => !VerifiableSymbolHelpers.IsProved(c.Member));
        return notChecked && StaticInitialization.RunsUncheckedCode(compilation, type)
            ? $"The static initialization of '{type.ToDisplayString()}' (its static constructor and static field initializers, which run before it is first used) " +
              $"is not [Verifiable] code, so it was not checked, and nothing here may rely on it: it may throw (#250). Make {Verified(type)} [Verifiable], or initialize it with constants"
            : null;
    }

    /// <summary>What to mark to have the code of <paramref name="type"/> checked: an interface takes no <c>[Verifiable]</c>.</summary>
    private static string Verified(INamedTypeSymbol type) => type.TypeKind == TypeKind.Interface ? "the assembly" : "the type";

    /// <summary>
    /// A type whose code is user code: not declared in .NET (decided by its assembly's name and signing key, not by its
    /// namespace), not in the <c>Verifiable.Contracts</c> assembly (by identity), not an enum or a delegate, neither of
    /// which has code of its own. An interface has: a static constructor, static initializers, members with bodies (#410).
    /// </summary>
    private static bool IsUserType(Compilation compilation, INamedTypeSymbol type) =>
        !CheckedCodeRules.IsFramework(type) && !CheckedCodeRules.IsContractsAssembly(compilation, type.OriginalDefinition.ContainingAssembly) &&
        type.TypeKind is not (TypeKind.Enum or TypeKind.Delegate);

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
    /// <item>in this compilation: a member written in source that is checked here (<see cref="UncheckedLocalSourceReason"/>:
    /// <c>[Verifiable]</c> code, whose failure to check fails the build), or a member the compiler wrote whose callees can
    /// all be relied on (<see cref="CheckedCodeRules.TryGetSynthesizedCallees"/>);</item>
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
            return UncheckedBoundaryCodeReason(method) ??
                   (method.IsImplicitlyDeclared
                       ? UncheckedLocalCompilerWrittenReason(compilation, method, visiting)
                       : UncheckedLocalSourceReason(compilation, method, visiting));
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
            var why = VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(type) ??
                (VerifiableSymbolHelpers.TemplateMemberReason(method) is { } memberReason ? memberReason + " (#343)" : "it is not the generator's fixed template");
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
    /// <c>PrintMembers</c>, <c>GetHashCode</c>, <c>Equals</c>, <c>Deconstruct</c>, clone, a class's implicit constructor):
    /// why it cannot be relied on, when a member it calls cannot be, or when what it calls cannot be named. An implicit
    /// constructor of a type that is not <c>[Verifiable]</c> also runs its instance member initializers, which nothing checked
    /// (#315), so it is relied on only when there are none.
    /// </summary>
    private static string? UncheckedLocalCompilerWrittenReason(Compilation compilation, IMethodSymbol method, HashSet<IMethodSymbol> visiting)
    {
        if (method.MethodKind is MethodKind.StaticConstructor || CheckedCodeRules.IsTrivialCompilerWritten(method) || !visiting.Add(method))
        {
            return null;
        }

        if (method.ContainingType is { } created && RunsUnprovedMemberInitializers(method, created))
        {
            return $"The constructor of '{created.ToDisplayString()}', which the compiler wrote, runs its member initializers, which are not [Verifiable] code, so they were not checked (#250). Make the type [Verifiable].";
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

    /// <summary>
    /// Why a member written in source in this compilation cannot be relied on (#315), or null when it can: it is checked
    /// here (<see cref="VerifiableSymbolHelpers.IsTrustedPureMethod(IMethodSymbol)"/>: <c>[Verifiable]</c> code that is not
    /// <see langword="extern"/>, a <c>[PureAxiom]</c>, a member a Verifiable generator wrote for a constrained type, a <c>[GeneratedRegex]</c>
    /// factory), or it is an accessor the compiler wrote, or a constructor that only stores its parameters
    /// (<see cref="IsStoringPrimaryConstructor"/>, <see cref="IsStoringConstructorBody"/>). The gatekeeper refuses a written call of anything else (<c>VER006</c>),
    /// but a call the compiler adds (a constructor, a <c>Dispose</c>, a <c>ToString</c>, an accessor, the override a call
    /// through a base type runs) it may never see, so the lowerer does not rely on it having done so.
    /// </summary>
    private static string? UncheckedLocalSourceReason(Compilation compilation, IMethodSymbol method, HashSet<IMethodSymbol> visiting)
    {
        // An abstract member runs no code of its own: the implementation that runs is checked where the call is resolved
        // to it, and a call that cannot be resolved is refused there (a virtual call on a type not known exactly).
        if (method.IsAbstract || CheckedCodeRules.IsTrivialCompilerWritten(method) || VerifiableSymbolHelpers.IsTrustedPureMethod(method))
        {
            return null;
        }

        if (IsStoringPrimaryConstructor(compilation, method, visiting) || IsStoringConstructorBody(compilation, method))
        {
            return null;
        }

        var scope = method switch
        {
            _ when VerifiableSymbolHelpers.IsCandidate(method) => "is [VerifiableCandidate] code, which is not proved yet",
            _ when VerifiableSymbolHelpers.IsExternMethod(method) => "is extern: it runs native code",
            _ when VerifiableSymbolHelpers.HasAttribute(method, VerifiableSymbolHelpers.UnverifiableAttr) => "is [Unverifiable]",
            _ => "is not [Verifiable] code",
        };
        var shown = method.MethodKind == MethodKind.Constructor
            ? $"The constructor '{method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}'"
            : $"'{method.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)}'";
        return $"{shown} {scope}, so it was not checked, and nothing here may rely on it: it may throw, or give a value its contract does not promise (#250). " +
               "Make it [Verifiable], or move this code to an [Unverifiable] shell.";
    }

    /// <summary>
    /// A primary constructor (<c>record R(int X)</c>, <c>class C(int x)</c>) whose code the compiler wrote and that runs
    /// nothing anyone wrote: it stores its parameters, its type has no instance member initializers, and the base
    /// constructor it calls is <see langword="object"/>'s or <c>ValueType</c>'s, or one that can be relied on, called with parameters
    /// as they are (<c>: B(X)</c>). A boundary DTO declared this way may be built by verified code without being
    /// <c>[Verifiable]</c>, as before #315.
    /// </summary>
    private static bool IsStoringPrimaryConstructor(Compilation compilation, IMethodSymbol ctor, HashSet<IMethodSymbol> visiting)
    {
        if (SingleDeclaration(ctor) is not Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax { ParameterList: not null } declaration ||
            ctor.ContainingType is not { } type)
        {
            return false;
        }

        if (InitializerProjection.HasInstanceMemberInitializers(type) || !visiting.Add(ctor))
        {
            return false;
        }

        if (type.BaseType is not { } baseType || baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            return true;
        }

        var baseCall = declaration.BaseList?.Types.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PrimaryConstructorBaseTypeSyntax>().FirstOrDefault();
        IMethodSymbol? baseCtor;
        if (baseCall is null)
        {
            baseCtor = baseType.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        }
        else
        {
            var parameters = new HashSet<string>(ctor.Parameters.Select(p => p.Name), StringComparer.Ordinal);
            if (!baseCall.ArgumentList.Arguments.All(a => a.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax id && parameters.Contains(id.Identifier.ValueText)) ||
                !compilation.ContainsSyntaxTree(baseCall.SyntaxTree))
            {
                return false;
            }

            baseCtor = compilation.GetSemanticModel(baseCall.SyntaxTree).GetSymbolInfo(baseCall).Symbol as IMethodSymbol;
        }

        return baseCtor is not null && UncheckedCodeReason(compilation, baseCtor, visiting) is null;
    }

    /// <summary>
    /// A constructor written in source whose body only stores values into the object's own fields and auto-properties
    /// (<c>A = a; this.B = 7;</c>): each value a parameter, a constant or <see langword="default"/>, through no conversion but a built-in
    /// implicit one. It has no <c>: base(...)</c> or <c>: this(...)</c>, its type no instance member initializers and no base
    /// type but <see langword="object"/> or <c>ValueType</c>. Such a body cannot throw and states nothing, so it is the stores the prover
    /// follows when it lowers the <see langword="new"/>; anything more (a contract, a call, a condition) needs the constructor checked.
    /// </summary>
    private static bool IsStoringConstructorBody(Compilation compilation, IMethodSymbol ctor)
    {
        if (SingleDeclaration(ctor) is not Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax { Initializer: null } declaration ||
            ctor.ContainingType is not { } type || !compilation.ContainsSyntaxTree(declaration.SyntaxTree))
        {
            return false;
        }

        if (type.BaseType is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) } ||
            InitializerProjection.HasInstanceMemberInitializers(type))
        {
            return false;
        }

        if (compilation.GetSemanticModel(declaration.SyntaxTree).GetOperation(declaration) is not Microsoft.CodeAnalysis.Operations.IConstructorBodyOperation body)
        {
            return false;
        }

        var statements = new[] { body.BlockBody, body.ExpressionBody }
            .Where(b => b is not null)
            .SelectMany(b => b!.Operations)
            .ToList();
        return statements.TrueForAll(statement => statement is Microsoft.CodeAnalysis.Operations.IExpressionStatementOperation
        {
            Operation: Microsoft.CodeAnalysis.Operations.ISimpleAssignmentOperation { IsRef: false } store,
        } && IsOwnStoredMember(store.Target, type) && IsStoredValue(compilation, store.Value, ctor));
    }

    /// <summary>The one declaration of instance constructor <paramref name="ctor"/>, or null for any other member or more than one.</summary>
    private static SyntaxNode? SingleDeclaration(IMethodSymbol ctor) =>
        ctor is { MethodKind: MethodKind.Constructor, IsStatic: false, DeclaringSyntaxReferences.Length: 1 }
            ? ctor.DeclaringSyntaxReferences[0].GetSyntax()
            : null;

    private static bool IsOwnStoredMember(Microsoft.CodeAnalysis.IOperation target, INamedTypeSymbol type) => target switch
    {
        Microsoft.CodeAnalysis.Operations.IFieldReferenceOperation { Field.IsStatic: false, Instance: Microsoft.CodeAnalysis.Operations.IInstanceReferenceOperation } field =>
            SymbolEqualityComparer.Default.Equals(field.Field.ContainingType, type),
        Microsoft.CodeAnalysis.Operations.IPropertyReferenceOperation { Property.IsStatic: false, Property.IsIndexer: false, Instance: Microsoft.CodeAnalysis.Operations.IInstanceReferenceOperation } property =>
            SymbolEqualityComparer.Default.Equals(property.Property.ContainingType, type) &&
            (property.Property.SetMethod is null ? property.Property.GetMethod is { } getter && CheckedCodeRules.IsTrivialCompilerWritten(getter)
                                                 : CheckedCodeRules.IsTrivialCompilerWritten(property.Property.SetMethod)),
        _ => false,
    };

    // A tuple conversion is built in, but may convert an element with a user-defined operator (#349).
    private static bool IsStoredValue(Compilation compilation, Microsoft.CodeAnalysis.IOperation value, IMethodSymbol ctor) => value switch
    {
        Microsoft.CodeAnalysis.Operations.IParameterReferenceOperation parameter => SymbolEqualityComparer.Default.Equals(parameter.Parameter.ContainingSymbol, ctor),
        Microsoft.CodeAnalysis.Operations.ILiteralOperation or Microsoft.CodeAnalysis.Operations.IDefaultValueOperation => true,
        Microsoft.CodeAnalysis.Operations.IConversionOperation { IsImplicit: true, OperatorMethod: null } conversion =>
            conversion.Conversion is { IsImplicit: true, IsUserDefined: false } &&
            !ExecutedCalls.ElementConversions(compilation, conversion.Operand.Type, conversion.Type).Any() &&
            IsStoredValue(compilation, conversion.Operand, ctor),
        _ => false,
    };

    /// <summary>
    /// A constructor the compiler wrote for a type that is not <c>[Verifiable]</c> and has instance member initializers,
    /// which it runs (a copy constructor copies instead).
    /// </summary>
    private static bool RunsUnprovedMemberInitializers(IMethodSymbol method, INamedTypeSymbol created)
    {
        if (method.MethodKind != MethodKind.Constructor || VerifiableSymbolHelpers.IsProved(created))
        {
            return false;
        }

        return !IsCopyConstructor(method) && InitializerProjection.HasInstanceMemberInitializers(created);
    }

    private static bool IsCopyConstructor(IMethodSymbol method) =>
        method.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type.OriginalDefinition, method.ContainingType.OriginalDefinition);

    private static bool IsCheckedHere(IMethodSymbol method) =>
        CheckedCodeRules.IsTrivialCompilerWritten(method) ||
        !method.IsAbstract && VerifiableSymbolHelpers.IsProved(method) && !VerifiableSymbolHelpers.IsExemptGeneratedCode(method);
}
