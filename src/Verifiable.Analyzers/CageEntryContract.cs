using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers.Smt;

namespace Verifiable.Analyzers;

/// <summary>
/// The cage entry contract (#333): the one list of the facts the prover may assume of a value where it enters a
/// <c>[Verifiable]</c> member (a parameter, the receiver, and the parts of each: fields, elements, the payload of a
/// <c>Nullable</c>), and how code that is not proved is kept from breaking each one. The prover's entry assumptions
/// (<c>CfgSsaLowerer.EmitParameterAssumptions</c> and the walks it starts) are labelled with the kinds in
/// <see cref="AssumptionKinds"/>, and <c>VER008</c> (<see cref="InboundBoundaryAnalyzer"/>) enforces every fact listed there for
/// every caller that is not proved (<see cref="VerifiableSymbolHelpers.IsProved"/>):
/// <list type="bullet">
/// <item><see cref="CageEntryFact.Requires"/> at every crossing: a member with a precondition is entered only from proved code
/// or through a generated <c>[InboundPort]</c> port, which checks it.</item>
/// <item><see cref="CageEntryFact.NonNull"/>, <see cref="CageEntryFact.NonDefaultArray"/> and <see cref="CageEntryFact.ClosedEnum"/>
/// at every crossing, unless the value passed cannot break it (<see langword="new"/>, a literal, a declared member, a non-null result a
/// proved member returns).</item>
/// <item><see cref="CageEntryFact.TypeRule"/> and <see cref="CageEntryFact.Invariant"/> where values are made: a type alias's
/// constructor checks <c>IsValid</c> at run time, and every <see langword="new"/>, <see langword="with"/> and member write of an <c>[Invariant]</c> type in code
/// that is not proved is <c>VER008</c>. A <see langword="default"/> of a struct can be made where no rule sees it, so for a
/// type whose default may break a fact (<see cref="IsNonDefaultable"/>) these facts are also checked at every crossing.</item>
/// <item>The facts of the parts of a value: by construction where the value's type is made only by checked code
/// whose default breaks none of them (<see cref="IsEnforcedByConstruction"/>), otherwise at every crossing, unless the value
/// passed is certain to keep them (<see cref="CertainValues"/>).</item>
/// </list>
/// The run-time half (#323): with <c>VerifiableRuntimeBoundaryChecks</c>, each proved member that relies on these facts starts
/// with a call of its generated entry guard (<see cref="EntryGuardEmitter"/>, <c>VER009</c>), which checks every fact of
/// <see cref="Facts"/> but <see cref="CageEntryFact.Requires"/> (each <c>Spec.Requires</c> checks itself then) of its receiver and
/// parameters and of all their parts, the way <see cref="Describe"/> lists them, and throws <c>PreconditionViolationException</c>
/// when one does not hold (<see cref="RuntimeCheckOf"/>).
/// </summary>
internal static class CageEntryContract
{
    /// <summary>
    /// The kind of every assumption the prover makes about a value it did not compute itself (a parameter, the receiver,
    /// a part of one), by the label it gives the assertion: the contract fact it is, or <see langword="null"/> for one that
    /// every value of the type has at run time (a range, a size limit) or that is only a consequence of, or a definition
    /// used by, a fact already listed. A view of <see cref="PremiseLedger"/> (#364): the rows that are allowed at entry.
    /// A label not here is not allowed at entry (<c>CageEntryContractTests</c>).
    /// </summary>
    internal static readonly ImmutableDictionary<string, CageEntryFact?> AssumptionKinds = PremiseLedger.Rows
        .Where(r => r.AllowedAtEntry)
        .ToImmutableDictionary(r => r.Name, r => r.EntryFact, StringComparer.Ordinal);

    /// <summary>The facts listed in <see cref="AssumptionKinds"/>: each one VER008 enforces.</summary>
    internal static IEnumerable<CageEntryFact> Facts =>
        AssumptionKinds.Values.Where(v => v.HasValue).Select(v => v!.Value).Distinct();

    /// <summary>
    /// How the run-time half of the contract (#323, <c>VerifiableRuntimeBoundaryChecks</c>) checks each fact where a member
    /// starts, or null for a fact it does not check. Every fact of <see cref="Facts"/> must have one
    /// (<c>RuntimeEntryGuardTests</c>): a fact the prover is allowed to assume is a fact the run-time checks check.
    /// </summary>
    internal static RuntimeEntryCheck? RuntimeCheckOf(CageEntryFact fact) =>
        PremiseLedger.EntryFactRows.FirstOrDefault(r => r.EntryFact == fact)?.RuntimeCheck;

    /// <summary>The settings that apply to members declared in <paramref name="tree"/> (null for metadata: another assembly's checked build has neither).</summary>
    internal static CageEntrySettings SettingsFor(Microsoft.CodeAnalysis.Diagnostics.AnalyzerOptions options, SyntaxTree? tree)
    {
        if (tree is null)
        {
            return default;
        }

        return SettingsFor(options.AnalyzerConfigOptionsProvider, tree);
    }

    /// <summary>The settings that apply to members declared in <paramref name="tree"/>, from the build's options as a generator sees them.</summary>
    internal static CageEntrySettings SettingsFor(Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider provider, SyntaxTree tree)
    {
        var global = provider.GlobalOptions;
        global.TryGetValue("build_property.VerifiableClosedEnums", out var closedEnums);
        global.TryGetValue("build_property.VerifiableNonDefaultImmutableArrays", out var nonDefault);
        var nonDefaultArrays = SmtBuildOptions.IsTrue(nonDefault);
        if (provider.GetOptions(tree).TryGetValue("verifiable.non_default_immutable_arrays", out var treeNonDefault) &&
            !string.IsNullOrWhiteSpace(treeNonDefault))
        {
            nonDefaultArrays = SmtBuildOptions.IsTrue(treeNonDefault);
        }

        return new CageEntrySettings(SmtBuildOptions.IsTrue(closedEnums), nonDefaultArrays);
    }

    /// <summary>Whether <paramref name="parameter"/> is <c>[AllowNull]</c>: its value may be null whatever its type says, so that is not assumed of it.</summary>
    internal static bool AllowsNull(IParameterSymbol parameter) =>
        parameter.GetAttributes().Any(a => a.AttributeClass is { Name: "AllowNullAttribute", ContainingNamespace: { Name: "CodeAnalysis", ContainingNamespace.Name: "Diagnostics" } });

    /// <summary>
    /// The declared values of <paramref name="type"/> when it is a closed enum: a <c>[Verifiable]</c> enum (by name, #250: a
    /// match only gives up values), or any enum with <paramref name="closedEnums"/>, that is not <c>[Flags]</c> and has members.
    /// Null for any other type.
    /// </summary>
    internal static IReadOnlyList<BigInteger>? ClosedEnumValues(ITypeSymbol type, bool closedEnums)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Enum } named ||
            named.GetAttributes().Any(a => string.Equals(a.AttributeClass?.ToDisplayString(), "System.FlagsAttribute", StringComparison.Ordinal)) ||
            (!closedEnums && !VerifiableSymbolHelpers.HasAttribute(named, VerifiableSymbolHelpers.VerifiableAttr)))
        {
            return null;
        }

        var seen = new HashSet<BigInteger>();
        var values = new List<BigInteger>();
        foreach (var field in named.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsConst && field.HasConstantValue && field.ConstantValue is not null)
            {
                var value = CfgSsaLowerer.ConvertToBigInteger(field.ConstantValue);
                if (seen.Add(value))
                {
                    values.Add(value);
                }
            }
        }

        return values.Count == 0 ? null : values;
    }

    /// <summary>
    /// Whether <paramref name="method"/> states a precondition (<c>Spec.Requires</c> or <c>Spec.RequiresWhen</c> in its leading
    /// contract block): a method, constructor, operator, conversion or accessor in this compilation, or one another assembly exports.
    /// </summary>
    internal static bool HasRequires(Compilation compilation, IMethodSymbol method)
    {
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        foreach (var reference in VerifiableSymbolHelpers.CodeSyntaxReferences(definition))
        {
            var node = reference.GetSyntax();
            if (node is not (BaseMethodDeclarationSyntax or AccessorDeclarationSyntax) || !compilation.ContainsSyntaxTree(node.SyntaxTree))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(node.SyntaxTree);
            foreach (var call in Verifiable.Shared.LeadingContractBlock.GetLeadingSpecCalls(node, c => VerifiableSymbolHelpers.BindsToSpec(model, c)))
            {
                if (model.GetSymbolInfo(call).Symbol is IMethodSymbol target &&
                    (VerifiableSymbolHelpers.IsSpecCall(target, "Requires") || VerifiableSymbolHelpers.IsSpecCall(target, "RequiresWhen")))
                {
                    return true;
                }
            }
        }

        return CfgSsaLowerer.MethodHasSpecRequires(compilation, definition);
    }

    /// <summary>
    /// Whether every value of <paramref name="type"/> keeps its rules and its parts' rules by construction, so they need not
    /// be checked again where it is passed: it is made only by checked code (<see cref="IsMadeByCheckedCode"/>) and its
    /// <see langword="default"/> breaks no fact (<see cref="IsNonDefaultable"/>). A default is made in places no rule can see
    /// (generic code's <see langword="default"/> and <c>new T()</c>, arrays the framework allocates, a builder's
    /// <c>Count</c>, <c>Array.Find</c> that finds nothing), so a struct whose default may break a fact has its facts
    /// checked at every crossing like any other value (#359 review).
    /// </summary>
    internal static bool IsEnforcedByConstruction(ITypeSymbol type, CageEntrySettings settings) =>
        IsMadeByCheckedCode(type) && !IsNonDefaultable(type, settings);

    /// <summary>
    /// Whether every value of <paramref name="type"/> other than its <see langword="default"/> is made by checked code: a
    /// type alias (its constructor checks <c>IsValid</c> at run time), a type with <c>[Invariant]</c> members (every
    /// <see langword="new"/>, <see langword="with"/> and member write outside proved code is <c>VER008</c>), or a proved type
    /// whose every constructor, and base type, is proved (so each construction is a crossing). So a value an explicit
    /// constructor of the type has just made keeps its rules and its parts' rules.
    /// </summary>
    internal static bool IsMadeByCheckedCode(ITypeSymbol type)
    {
        // A Result is made by Ok and Fail, which are [PureAxiom]: a call of one is not a crossing, so nothing has checked
        // the payload it was given (#403).
        if (type is not INamedTypeSymbol named || type is ITypeParameterSymbol || IsResult(type))
        {
            return false;
        }

        if (SmtTypeSystem.TryGetConstrainedUnderlying(named, out _) || SmtTypeSystem.GetInvariantMembers(named).Count > 0)
        {
            return true;
        }

        for (INamedTypeSymbol? cur = named; cur is not null && cur.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); cur = cur.BaseType)
        {
            if (Bcl.BclTrust.IsFrameworkType(cur) && cur.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
            {
                return false;
            }

            if (!VerifiableSymbolHelpers.IsProved(cur) || cur.InstanceConstructors.Any(c => !VerifiableSymbolHelpers.IsProved(c)))
            {
                return false;
            }
        }

        return named.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;
    }

    /// <summary>
    /// Whether a proof relies on what <paramref name="target"/> assumes on entry: it is proved and runs a body the prover
    /// checked. Not a <c>[PureAxiom]</c> or <see langword="extern"/> member (no proof of its body; a <c>[PureAxiom]</c>'s own calls are
    /// crossings, #340), a member of the generator's constrained-type template (it reads <c>Value</c> and calls
    /// <c>IsValid</c> on the underlying value), or the getter of an auto-property (it reads a field). Its preconditions
    /// count all the same (<c>InboundBoundaryAnalyzer</c>). A call of a member exempt here is not checked for its entry facts,
    /// so what it returns is certain only where its receiver is (<see cref="CertainValues"/>).
    /// </summary>
    internal static bool ProofReliesOnEntry(IMethodSymbol target)
    {
        if (!VerifiableSymbolHelpers.IsProved(target) || target.IsExtern || VerifiableSymbolHelpers.HasAttribute(target, VerifiableSymbolHelpers.PureAxiomAttr))
        {
            return false;
        }

        return !VerifiableSymbolHelpers.IsGeneratedConstrainedMember(target) &&
               !IsCompilerMemberOfTemplate(target) &&
               !StorageAnalysis.IsAutoGetter(target);
    }

    /// <summary>
    /// A member the compiler writes for a constrained struct whose template is the generator's (its <c>==</c>,
    /// <c>Equals</c>, <c>GetHashCode</c>): it only calls members of the underlying .NET type
    /// (<see cref="VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason"/>).
    /// </summary>
    private static bool IsCompilerMemberOfTemplate(IMethodSymbol target) =>
        target is { IsImplicitlyDeclared: true, ContainingType: { IsGenericType: false, ContainingType: null } type } &&
        VerifiableSymbolHelpers.IsConstrainedStruct(type) &&
        type.Locations.Any(l => l.IsInSource) &&
        VerifiableSymbolHelpers.ConstrainedTemplateUserCodeReason(type) is null;

    /// <summary>
    /// The facts a crossing into a proved member assumes of the value passed for <paramref name="parameter"/> (its type
    /// as the call sees it), less those its type keeps by construction. An <see langword="out"/> parameter has none: its value
    /// is set before it is read.
    /// </summary>
    internal static List<EntryFact> ParameterFacts(IParameterSymbol parameter, CageEntrySettings settings)
    {
        // Generic code takes what a type parameter holds as checked, and it cannot check it: the call does (ReachOf).
        var walker = new FactWalker(settings, ReachOf(parameter.OriginalDefinition.Type, settings));
        if (parameter.RefKind == RefKind.Out)
        {
            return walker.Collected;
        }

        walker.Value(parameter.Type, parameter.OriginalDefinition.Type, parameter.Name, aboutAPart: false, allowsNull: AllowsNull(parameter));
        if (!settings.NonDefaultArrays && VerifiableSymbolHelpers.IsNonDefaultParameter(parameter, globalNonDefault: false))
        {
            walker.Add(CageEntryFact.NonDefaultArray, Statement(CageEntryFact.NonDefaultArray, parameter.Name, parameter.Type, fromMember: true), aboutAPart: false);
        }

        return walker.Collected;
    }

    /// <summary>
    /// The facts a proved instance member assumes of the parts of its receiver, of type <paramref name="receiverType"/>: none
    /// when the type keeps them by construction. The receiver itself is not null when the member runs.
    /// </summary>
    internal static List<EntryFact> ReceiverFacts(ITypeSymbol receiverType, CageEntrySettings settings)
    {
        var walker = new FactWalker(settings, ReachOf(receiverType.OriginalDefinition, settings));
        if (!IsEnforcedByConstruction(receiverType, settings))
        {
            walker.Shape(receiverType, Describe(receiverType, settings), "this", aboutAPart: false);
        }

        return walker.Collected;
    }

    /// <summary>
    /// Whether the <see langword="default"/> value of <paramref name="type"/> may break a fact the prover assumes of a value of the type:
    /// a type alias or a struct with <c>[Invariant]</c> members (its rule is not known to admit the default), a closed enum
    /// with no member 0, an <c>ImmutableArray</c> when every one is non-default, and a struct, tuple or record struct with a part
    /// that is one of these, or that is a reference its type says is not null. A reference type's default is null, which
    /// <see cref="CageEntryFact.NonNull"/> covers where it is passed. <c>Result&lt;T, TError&gt;</c>'s default is a failure whose
    /// payload is not read.
    /// </summary>
    internal static bool IsNonDefaultable(ITypeSymbol type, CageEntrySettings settings) =>
        IsNonDefaultableCore(type, settings, [with(SymbolEqualityComparer.Default)], 0);

    private static bool IsNonDefaultableCore(ITypeSymbol type, CageEntrySettings settings, HashSet<ITypeSymbol> visited, int depth)
    {
        if (!type.IsValueType || type is ITypeParameterSymbol || depth > MaxDepth || !visited.Add(type))
        {
            return false;
        }

        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }

        if (ClosedEnumValues(type, settings.ClosedEnums) is { } values)
        {
            return !values.Contains(BigInteger.Zero);
        }

        if (VerifiableSymbolHelpers.IsImmutableArrayType(type))
        {
            return settings.NonDefaultArrays;
        }

        if (SmtTypeSystem.TryGetConstrainedUnderlying(type, out _) || SmtTypeSystem.GetInvariantMembers(type).Count > 0)
        {
            return true;
        }

        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            return tuple.TupleElements.Any(e => IsNonNull(e.Type, e.CorrespondingTupleField?.OriginalDefinition.Type ?? e.Type) || IsNonDefaultableCore(e.Type, settings, visited, depth + 1));
        }

        if (type.TypeKind == TypeKind.Enum || Bcl.BclTrust.IsFrameworkType(type) || IsResult(type))
        {
            return false;
        }

        return InstanceFields(type).Any(field => IsUnsafeDefaultField(field, settings, visited, depth));
    }

    /// <summary>Whether the <see langword="default"/> value of <paramref name="field"/> may break a fact: see <see cref="IsNonDefaultable"/>.</summary>
    private static bool IsUnsafeDefaultField(IFieldSymbol field, CageEntrySettings settings, HashSet<ITypeSymbol> visited, int depth) =>
        IsNonNull(field.Type, field.OriginalDefinition.Type) ||
        (!settings.NonDefaultArrays && IsNonDefaultField(field)) ||
        IsNonDefaultableCore(field.Type, settings, visited, depth + 1);

    /// <summary>Whether a value of <paramref name="type"/> (declared as <paramref name="declared"/>) is assumed not null: <see cref="CageEntryFact.NonNull"/>.</summary>
    internal static bool IsNonNull(ITypeSymbol type, ITypeSymbol declared)
    {
        if (type.NullableAnnotation != NullableAnnotation.NotAnnotated)
        {
            return false;
        }

        if (type is ITypeParameterSymbol typeParameter)
        {
            return !typeParameter.HasValueTypeConstraint && !typeParameter.HasUnmanagedTypeConstraint;
        }

        if (!type.IsReferenceType)
        {
            return false;
        }

        // A string is assumed not null only as the value of a type parameter whose type argument is not nullable (#268).
        return type.SpecialType != SpecialType.System_String || declared is ITypeParameterSymbol;
    }

    /// <summary>
    /// How many parts down from a value the entry facts are checked. The prover assumes none deeper (#402): the one
    /// limit of both, so they cannot drift apart.
    /// </summary>
    internal const int MaxDepth = 8;

    /// <summary>
    /// How deep, no further than <paramref name="budget"/> parts down, a reader of a value of <paramref name="type"/>
    /// assumes that a part is not null or not a default <c>ImmutableArray</c>, not counting the parts of a type that keeps
    /// them by construction (<see cref="IsEnforcedByConstruction"/>): 0 for the value itself, -1 for none. A hand-off
    /// uses it to find the facts a reader would assume past what was checked (#409). The type rules and closed enums are
    /// not counted: every hand-off proves those of every part. A field that holds a value of a type it is already inside
    /// is counted itself and not followed: the prover assumes of a type's fields once on a path, and cannot read the fields
    /// of such a value (#328, so a change there must revisit this). A collection's items are followed.
    /// </summary>
    internal static int DeepestReferenceFact(ITypeSymbol type, CageEntrySettings settings, int budget)
    {
        var deepest = budget >= 0 && type.IsReferenceType && IsNonNull(type, type) ? 0 : -1;
        return Math.Max(deepest, DeepestPartFact(type, settings, budget, [], [with(SymbolEqualityComparer.Default), type]));
    }

    private static int DeepestPartFact(
        ITypeSymbol type, CageEntrySettings settings, int budget, Dictionary<(ITypeSymbol, int), int> found, HashSet<ITypeSymbol> inside)
    {
        var shape = Describe(type, settings);
        var deepest = budget >= 0 && shape.Own.Contains(CageEntryFact.NonDefaultArray) ? 0 : -1;
        if (budget <= 0 || (shape.KeptByConstructionApplies && IsEnforcedByConstruction(type, settings)))
        {
            return deepest;
        }

        if (found.TryGetValue((type, budget), out var known))
        {
            return known;
        }

        foreach (var part in shape.Parts)
        {
            var below = DeepestThroughPart(part, settings, budget, found, inside);
            if (below >= 0) deepest = Math.Max(deepest, below + 1);
        }

        found[(type, budget)] = deepest;
        return deepest;
    }

    /// <summary><see cref="DeepestPartFact"/> of one part: how deep below the part, 0 for the part itself, -1 for none.</summary>
    private static int DeepestThroughPart(
        ValuePart part, CageEntrySettings settings, int budget, Dictionary<(ITypeSymbol, int), int> found, HashSet<ITypeSymbol> inside)
    {
        var below = part.NonDefaultMember || (!part.AllowsNull && IsNonNull(part.Type, part.Declared)) ? 0 : -1;
        var added = inside.Add(part.Type);
        if (added || part.Kind != ValuePartKind.Field)
        {
            below = Math.Max(below, DeepestPartFact(part.Type, settings, budget - 1, found, inside));
        }

        if (added) inside.Remove(part.Type);
        return below;
    }

    /// <summary>
    /// How deep a reader assumes facts of the parts of a value handed to a place declared as <paramref name="declared"/>.
    /// Generic code is proved without looking inside its type parameters, and what it gets back from a type parameter is
    /// taken as checked, so where the declared type holds one, the parts are checked <see cref="MaxDepth"/> below it,
    /// not below the value (#409): every hand-off to generic code keeps that, so generic code need prove nothing of a
    /// type parameter's parts. Otherwise <see cref="MaxDepth"/>.
    /// </summary>
    internal static int ReachOf(ITypeSymbol? declared, CageEntrySettings settings)
    {
        var below = declared is null ? -1 : TypeParameterDepth(declared, settings, [with(SymbolEqualityComparer.Default)], 0);
        return below < 0 ? MaxDepth : below + MaxDepth;
    }

    /// <summary>
    /// How far <see cref="TypeParameterDepth"/> follows a declared type. Only a generic type that holds ever larger
    /// constructions of itself has no end, and it ends here.
    /// </summary>
    private const int TypeSearchDepth = 64;

    /// <summary>How deep in a value of <paramref name="type"/> a reader meets a value of a type parameter, or -1.</summary>
    private static int TypeParameterDepth(ITypeSymbol type, CageEntrySettings settings, HashSet<ITypeSymbol> inside, int depth)
    {
        if (type is ITypeParameterSymbol) return 0;
        // A type that goes on past the search is taken to hold one there, so that everything down to there is checked.
        if (depth == TypeSearchDepth) return 0;
        if (!inside.Add(type)) return -1;

        var deepest = -1;
        foreach (var part in Describe(type, settings).Parts)
        {
            var below = TypeParameterDepth(part.Type, settings, inside, depth + 1);
            if (below >= 0) deepest = Math.Max(deepest, below + 1);
        }

        inside.Remove(type);
        return deepest;
    }

    /// <summary>The stored instance fields of <paramref name="type"/> and its base types (auto-properties' backing fields too).</summary>
    private static IEnumerable<IFieldSymbol> InstanceFields(ITypeSymbol type)
    {
        for (var cur = type; cur is not null && cur.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); cur = cur.BaseType)
        {
            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>())
            {
                if (!field.IsStatic && !field.IsConst)
                {
                    yield return field;
                }
            }
        }
    }

    /// <summary>Whether a field (or the property it backs) is marked <c>[NonDefault]</c>.</summary>
    private static bool IsNonDefaultField(IFieldSymbol field) =>
        VerifiableSymbolHelpers.IsNonDefaultMember(field.AssociatedSymbol ?? field, field.ContainingType, globalNonDefault: false);

    private static bool IsResult(ITypeSymbol type) =>
        type is INamedTypeSymbol named &&
        string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal);

    /// <summary>
    /// What a value of <paramref name="type"/> is assumed to keep, one level deep: the facts of the type itself
    /// (<see cref="ValueShape.Own"/>), and the parts a reader of the value reads next (<see cref="ValueShape.Parts"/>), each
    /// with the facts of its own type in turn. The prover assumes them level by level; the static walk below (for
    /// <c>VER008</c>) and the run-time entry guards (<see cref="EntryGuardEmitter"/>, #323) both follow this one description,
    /// so they cannot drift apart. That a value is not null is a fact of the place that holds it, not of its type
    /// (<see cref="IsNonNull"/>); so is a member's <c>[NonDefault]</c> (<see cref="ValuePart.NonDefaultMember"/>).
    /// </summary>
    internal static ValueShape Describe(ITypeSymbol type, CageEntrySettings settings)
    {
        var shape = new ValueShape();
        if (DescribeLeaf(type, settings, shape))
        {
            return shape;
        }

        shape.KeptByConstructionApplies = true;
        if (SmtTypeSystem.TryGetConstrainedUnderlying(type, out _))
        {
            shape.Own.Add(CageEntryFact.TypeRule);
        }

        if (SmtTypeSystem.GetInvariantMembers(type).Count > 0)
        {
            shape.Own.Add(CageEntryFact.Invariant);
        }

        DescribeParts(type, settings, shape.Parts);
        return shape;
    }

    /// <summary>
    /// Describes a value that is not a composite (a nullable, an enum, an <c>ImmutableArray</c>, a type parameter or a
    /// delegate) into <paramref name="shape"/>; false for a composite, which <see cref="Describe"/> goes on with.
    /// </summary>
    private static bool DescribeLeaf(ITypeSymbol type, CageEntrySettings settings, ValueShape shape)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            shape.Parts.Add(new ValuePart(ValuePartKind.Payload, nullable.TypeArguments[0], nullable.TypeArguments[0], string.Empty, AllowsNull: true));
            return true;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            if (ClosedEnumValues(type, settings.ClosedEnums) is not null)
            {
                shape.Own.Add(CageEntryFact.ClosedEnum);
            }

            return true;
        }

        if (VerifiableSymbolHelpers.IsImmutableArrayType(type) && type is INamedTypeSymbol array)
        {
            if (settings.NonDefaultArrays)
            {
                shape.Own.Add(CageEntryFact.NonDefaultArray);
            }

            shape.Parts.Add(new ValuePart(ValuePartKind.Element, array.TypeArguments[0], array.TypeArguments[0], "[i]"));
            return true;
        }

        return type is ITypeParameterSymbol || type.TypeKind == TypeKind.Delegate;
    }

    /// <summary>The parts of a value of <paramref name="type"/> (not a nullable, an enum, an <c>ImmutableArray</c>, a type parameter or a delegate).</summary>
    private static void DescribeParts(ITypeSymbol type, CageEntrySettings settings, List<ValuePart> parts)
    {
        if (TryDescribeItems(type, parts))
        {
            return;
        }

        // A type alias's value is its generated Value, the same part in every compilation that sees the type (the
        // generator's own declaration of it is left out below, so the walk does not depend on whether it is seen).
        if (SmtTypeSystem.TryGetConstrainedUnderlying(type, out var underlying) && underlying is not null)
        {
            parts.Add(new ValuePart(ValuePartKind.AliasValue, underlying, underlying, ".Value"));
        }

        foreach (var field in InstanceFields(type))
        {
            if (IsConstrainedTemplateField(field))
            {
                continue;
            }

            parts.Add(new ValuePart(
                ValuePartKind.Field, field.Type, field.OriginalDefinition.Type, "." + FieldName(field),
                NonDefaultMember: !settings.NonDefaultArrays && IsNonDefaultField(field), Member: field));
        }
    }

    /// <summary>
    /// The parts of a value whose parts are not its fields: the elements of a tuple or an array, the items of a framework
    /// collection, the payload of a <c>Result</c>, and none of an interface. False for any other type.
    /// </summary>
    private static bool TryDescribeItems(ITypeSymbol type, List<ValuePart> parts)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            DescribeTupleElements(tuple, parts);
        }
        else if (Bcl.BclTrust.IsFrameworkType(type))
        {
            DescribeFrameworkItems(type, parts);
        }
        else if (type is IArrayTypeSymbol arrayType)
        {
            parts.Add(new ValuePart(ValuePartKind.Element, arrayType.ElementType, arrayType.ElementType, "[i]"));
        }
        else if (IsResult(type))
        {
            DescribeResultPayload((INamedTypeSymbol)type, parts);
        }
        else
        {
            return type.TypeKind == TypeKind.Interface;
        }

        return true;
    }

    /// <summary>
    /// The one part of a <c>Result</c> the prover assumes facts of: the <c>Value</c> of a success. It assumes nothing of
    /// the <c>Error</c>, and the <c>Value</c> of a failure is not read.
    /// </summary>
    private static void DescribeResultPayload(INamedTypeSymbol result, List<ValuePart> parts)
    {
        var value = result.GetMembers("Value").OfType<IPropertySymbol>().First();
        parts.Add(new ValuePart(ValuePartKind.SuccessValue, value.Type, value.OriginalDefinition.Type, ".Value"));
    }

    /// <summary>The elements of a tuple, each a part.</summary>
    private static void DescribeTupleElements(INamedTypeSymbol tuple, List<ValuePart> parts)
    {
        for (var i = 0; i < tuple.TupleElements.Length; i++)
        {
            var element = tuple.TupleElements[i];
            parts.Add(new ValuePart(ValuePartKind.TupleElement, element.Type, element.CorrespondingTupleField?.OriginalDefinition.Type ?? element.Type, "." + element.Name, Index: i, Member: element));
        }
    }

    /// <summary>A framework collection's elements, keys and values, which keep their types' rules: one part per type argument.</summary>
    private static void DescribeFrameworkItems(ITypeSymbol type, List<ValuePart> parts)
    {
        if (type is not INamedTypeSymbol { IsGenericType: true } generic)
        {
            return;
        }

        for (var i = 0; i < generic.TypeArguments.Length; i++)
        {
            parts.Add(new ValuePart(ValuePartKind.FrameworkItem, generic.TypeArguments[i], generic.TypeArguments[i], "[i]", Index: i));
        }
    }

    /// <summary>A field the constrained-type template declares (the storage of <c>Value</c>), which <see cref="ValuePartKind.AliasValue"/> stands for.</summary>
    private static bool IsConstrainedTemplateField(IFieldSymbol field) =>
        (field.AssociatedSymbol ?? field).Locations.Any(l => l.IsInSource && VerifiableSymbolHelpers.IsConstrainedStructTemplateOutput(l.SourceTree));

    /// <summary>The name a field is known by: the property an auto-property's backing field stores.</summary>
    internal static string FieldName(IFieldSymbol field) => field.AssociatedSymbol?.Name ?? field.Name;

    /// <summary>
    /// The statement of <paramref name="fact"/> about the value at <paramref name="path"/> (of type <paramref name="type"/>):
    /// what a <c>VER008</c> report says, and what a run-time guard says when the value breaks it.
    /// </summary>
    internal static string Statement(CageEntryFact fact, string path, ITypeSymbol type, bool fromMember = false) =>
        "`" + path + "` " + StatementTail(fact, type, fromMember);

    /// <summary>The words of <see cref="Statement"/> after the path.</summary>
    internal static string StatementTail(CageEntryFact fact, ITypeSymbol type, bool fromMember = false) => fact switch
    {
        CageEntryFact.NonNull => "is not null",
        CageEntryFact.NonDefaultArray => fromMember ? "is not a default ImmutableArray ([NonDefault])" : "is not a default ImmutableArray",
        CageEntryFact.ClosedEnum => $"is a declared member of `{type.Name}`",
        CageEntryFact.TypeRule => $"meets `{type.Name}.IsValid`",
        CageEntryFact.Invariant => $"keeps the `[Invariant]` rules of `{type.Name}`",
        _ => "meets the member's `Spec.Requires`",
    };

    /// <summary>Walks a value's type the way the prover's entry assumptions do (<see cref="Describe"/>), collecting the facts they make.</summary>
    private sealed class FactWalker(CageEntrySettings settings, int reach)
    {
        private readonly HashSet<ITypeSymbol> _visiting = [with(SymbolEqualityComparer.IncludeNullability)];
        private readonly HashSet<string> _seen = [with(StringComparer.Ordinal)];
        private int _depth;

        public List<EntryFact> Collected { get; } = [];

        public void Add(CageEntryFact fact, string statement, bool aboutAPart)
        {
            if (_seen.Add(statement))
            {
                Collected.Add(new EntryFact(fact, statement, aboutAPart));
            }
        }

        /// <summary>The facts of a value of <paramref name="type"/> (declared as <paramref name="declared"/>), named <paramref name="path"/> (<c>order.Lines[i]</c>).</summary>
        public void Value(ITypeSymbol type, ITypeSymbol declared, string path, bool aboutAPart, bool allowsNull)
        {
            if (_depth > reach || !_visiting.Add(type))
            {
                return;
            }

            _depth++;
            try
            {
                if (!allowsNull && IsNonNull(type, declared))
                {
                    Add(CageEntryFact.NonNull, Statement(CageEntryFact.NonNull, path, type), aboutAPart);
                }

                // The rules of a type alias, of an [Invariant] type and of the parts of a type made only by checked code hold by
                // construction, unless the type's default may break them.
                var shape = Describe(type, settings);
                if (!shape.KeptByConstructionApplies || !IsEnforcedByConstruction(type, settings))
                {
                    Shape(type, shape, path, aboutAPart);
                }
            }
            finally
            {
                _depth--;
                _visiting.Remove(type);
            }
        }

        /// <summary>The facts of the type of a value called <paramref name="path"/>, and of its parts, but not that it is not null.</summary>
        public void Shape(ITypeSymbol type, ValueShape shape, string path, bool aboutAPart)
        {
            foreach (var fact in shape.Own)
            {
                Add(fact, Statement(fact, path, type), aboutAPart);
            }

            foreach (var part in shape.Parts)
            {
                var partPath = path + part.Suffix;
                var partIsAPart = aboutAPart || part.Kind != ValuePartKind.Payload;
                if (part.NonDefaultMember)
                {
                    Add(CageEntryFact.NonDefaultArray, Statement(CageEntryFact.NonDefaultArray, partPath, part.Type, fromMember: true), partIsAPart);
                }

                Value(part.Type, part.Declared, partPath, partIsAPart, part.AllowsNull);
            }
        }
    }
}
