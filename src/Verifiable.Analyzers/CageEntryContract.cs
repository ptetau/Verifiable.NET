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
/// The run-time half of the contract (#323) is not here yet.
/// </summary>
internal static class CageEntryContract
{
    /// <summary>
    /// The kind of every assumption the prover makes about a value it did not compute itself (a parameter, the receiver,
    /// a part of one), by the label it gives the assertion: the contract fact it is, or <see langword="null"/> for one that
    /// every value of the type has at run time (a range, a size limit) or that is only a consequence of, or a definition
    /// used by, a fact already listed. A label not here is not allowed at entry (<c>CageEntryContractTests</c>).
    /// </summary>
    internal static readonly ImmutableDictionary<string, CageEntryFact?> AssumptionKinds = new Dictionary<string, CageEntryFact?>(StringComparer.Ordinal)
    {
        ["Requires"] = CageEntryFact.Requires,
        ["NonNullReference"] = CageEntryFact.NonNull,
        ["NonDefault"] = CageEntryFact.NonDefaultArray,
        ["ClosedEnum"] = CageEntryFact.ClosedEnum,
        ["TypeAlias"] = CageEntryFact.TypeRule,
        ["TypeInvariant"] = CageEntryFact.Invariant,

        // True of every value of the type at run time.
        ["TypeRange"] = null,
        ["EnumRange"] = null,
        ["CollectionAxiom"] = null,
        ["SpanAxiom"] = null,
        ["StringAxiom"] = null,
        ["IndexRange"] = null,
        ["CalendarAxiom"] = null,

        // Consequences of a listed fact, or the definitions of the terms it is written with.
        ["DecimalRound"] = null,
        ["DecimalRounding"] = null,
        ["IntegerRounding"] = null,
        ["SsaBinding"] = null,
        ["HelperBody"] = null,
        ["CalleeEnsures"] = null,
        ["FormatAxiom"] = null,
        ["LinqCountAxiom"] = null,
        ["SumUnfolding"] = null,
        ["SumCongruence"] = null,
        ["BitVecLink"] = null,
        ["FloatMathFact"] = null,
        ["SqrtFact"] = null,
        ["FloatRemainder"] = null,
        ["ParseAxiom"] = null,
        ["DecimalRange"] = null,
        ["GuidRange"] = null,
        ["NonNullCtor"] = null,
        ["TypeParameterValue"] = null,
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>The facts listed in <see cref="AssumptionKinds"/>: each one VER008 enforces.</summary>
    internal static IEnumerable<CageEntryFact> Facts =>
        AssumptionKinds.Values.Where(v => v.HasValue).Select(v => v!.Value).Distinct();

    /// <summary>The settings that apply to members declared in <paramref name="tree"/> (null for metadata: another assembly's checked build has neither).</summary>
    internal static CageEntrySettings SettingsFor(Microsoft.CodeAnalysis.Diagnostics.AnalyzerOptions options, SyntaxTree? tree)
    {
        if (tree is null)
        {
            return default;
        }

        var global = options.AnalyzerConfigOptionsProvider.GlobalOptions;
        global.TryGetValue("build_property.VerifiableClosedEnums", out var closedEnums);
        global.TryGetValue("build_property.VerifiableNonDefaultImmutableArrays", out var nonDefault);
        var nonDefaultArrays = SmtBuildOptions.IsTrue(nonDefault);
        if (options.AnalyzerConfigOptionsProvider.GetOptions(tree).TryGetValue("verifiable.non_default_immutable_arrays", out var treeNonDefault) &&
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
        if (type is not INamedTypeSymbol named || type is ITypeParameterSymbol)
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
        var walker = new FactWalker(settings);
        if (parameter.RefKind == RefKind.Out)
        {
            return walker.Collected;
        }

        walker.Value(parameter.Type, parameter.OriginalDefinition.Type, parameter.Name, aboutAPart: false, allowsNull: AllowsNull(parameter));
        if (!settings.NonDefaultArrays && VerifiableSymbolHelpers.IsNonDefaultParameter(parameter, globalNonDefault: false))
        {
            walker.Add(CageEntryFact.NonDefaultArray, $"`{parameter.Name}` is not a default ImmutableArray ([NonDefault])", aboutAPart: false);
        }

        return walker.Collected;
    }

    /// <summary>
    /// The facts a proved instance member assumes of the parts of its receiver, of type <paramref name="receiverType"/>: none
    /// when the type keeps them by construction. The receiver itself is not null when the member runs.
    /// </summary>
    internal static List<EntryFact> ReceiverFacts(ITypeSymbol receiverType, CageEntrySettings settings)
    {
        var walker = new FactWalker(settings);
        if (!IsEnforcedByConstruction(receiverType, settings))
        {
            walker.OwnRules(receiverType, "this", aboutAPart: false);
            walker.Parts(receiverType, "this");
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

    private const int MaxDepth = 8;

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

    /// <summary>Walks a value's type the way the prover's entry assumptions do, collecting the facts they make.</summary>
    private sealed class FactWalker(CageEntrySettings settings)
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
            if (_depth > MaxDepth || !_visiting.Add(type))
            {
                return;
            }

            _depth++;
            try
            {
                ValueCore(type, declared, path, aboutAPart, allowsNull);
            }
            finally
            {
                _depth--;
                _visiting.Remove(type);
            }
        }

        private void ValueCore(ITypeSymbol type, ITypeSymbol declared, string path, bool aboutAPart, bool allowsNull)
        {
            if (!allowsNull && IsNonNull(type, declared))
            {
                Add(CageEntryFact.NonNull, $"`{path}` is not null", aboutAPart);
            }

            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                Value(nullable.TypeArguments[0], nullable.TypeArguments[0], path, aboutAPart, allowsNull: true);
                return;
            }

            if (type.TypeKind == TypeKind.Enum)
            {
                EnumFacts(type, path, aboutAPart);
                return;
            }

            if (VerifiableSymbolHelpers.IsImmutableArrayType(type) && type is INamedTypeSymbol array)
            {
                ArrayFacts(array, path, aboutAPart);
                return;
            }

            // The rules of a type alias, of an [Invariant] type and of the parts of a type made only by checked code hold by
            // construction, unless the type's default may break them.
            if (type is ITypeParameterSymbol || type.TypeKind == TypeKind.Delegate || IsEnforcedByConstruction(type, settings))
            {
                return;
            }

            OwnRules(type, path, aboutAPart);

            if (type is INamedTypeSymbol { IsTupleType: true } tuple)
            {
                foreach (var element in tuple.TupleElements)
                {
                    Value(element.Type, element.CorrespondingTupleField?.OriginalDefinition.Type ?? element.Type, $"{path}.{element.Name}", aboutAPart: true, allowsNull: false);
                }

                return;
            }

            if (Bcl.BclTrust.IsFrameworkType(type))
            {
                FrameworkItems(type, path);
                return;
            }

            if (type is IArrayTypeSymbol arrayType)
            {
                Value(arrayType.ElementType, arrayType.ElementType, $"{path}[i]", aboutAPart: true, allowsNull: false);
                return;
            }

            Parts(type, path);
        }

        /// <summary>The rules of a type alias or a type with <c>[Invariant]</c> members, of a value of it called <paramref name="path"/>.</summary>
        public void OwnRules(ITypeSymbol type, string path, bool aboutAPart)
        {
            if (SmtTypeSystem.TryGetConstrainedUnderlying(type, out _))
            {
                Add(CageEntryFact.TypeRule, $"`{path}` meets `{type.Name}.IsValid`", aboutAPart);
            }

            if (SmtTypeSystem.GetInvariantMembers(type).Count > 0)
            {
                Add(CageEntryFact.Invariant, $"`{path}` keeps the `[Invariant]` rules of `{type.Name}`", aboutAPart);
            }
        }

        private void EnumFacts(ITypeSymbol type, string path, bool aboutAPart)
        {
            if (ClosedEnumValues(type, settings.ClosedEnums) is not null)
            {
                Add(CageEntryFact.ClosedEnum, $"`{path}` is a declared member of `{type.Name}`", aboutAPart);
            }
        }

        private void ArrayFacts(INamedTypeSymbol array, string path, bool aboutAPart)
        {
            if (settings.NonDefaultArrays)
            {
                Add(CageEntryFact.NonDefaultArray, $"`{path}` is not a default ImmutableArray", aboutAPart);
            }

            Value(array.TypeArguments[0], array.TypeArguments[0], $"{path}[i]", aboutAPart: true, allowsNull: false);
        }

        /// <summary>A framework collection's elements, keys and values keep their types' rules.</summary>
        private void FrameworkItems(ITypeSymbol type, string path)
        {
            if (type is not INamedTypeSymbol { IsGenericType: true } generic)
            {
                return;
            }

            foreach (var argument in generic.TypeArguments)
            {
                Value(argument, argument, $"{path}[i]", aboutAPart: true, allowsNull: false);
            }
        }

        /// <summary>The name a field is known by: the property an auto-property's backing field stores.</summary>
        private static string FieldName(IFieldSymbol field) => field.AssociatedSymbol?.Name ?? field.Name;

        /// <summary>The facts of the fields of a value of <paramref name="type"/>, called <paramref name="path"/>.</summary>
        public void Parts(ITypeSymbol type, string path)
        {
            if (type.TypeKind is TypeKind.Enum or TypeKind.Delegate or TypeKind.Interface || type is ITypeParameterSymbol || Bcl.BclTrust.IsFrameworkType(type))
            {
                return;
            }

            foreach (var field in InstanceFields(type))
            {
                var fieldPath = $"{path}.{FieldName(field)}";
                if (!settings.NonDefaultArrays && IsNonDefaultField(field))
                {
                    Add(CageEntryFact.NonDefaultArray, $"`{fieldPath}` is not a default ImmutableArray ([NonDefault])", aboutAPart: true);
                }

                Value(field.Type, field.OriginalDefinition.Type, fieldPath, aboutAPart: true, allowsNull: false);
            }
        }
    }
}
