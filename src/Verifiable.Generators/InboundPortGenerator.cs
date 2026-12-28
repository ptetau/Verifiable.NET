using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

#if VERIFIABLE_ANALYZERS
namespace Verifiable.Analyzers.GeneratorReplay;

using Verifiable.Analyzers;
using Verifiable.Generators;
#else
namespace Verifiable.Generators;

using Verifiable.Analyzers;
#endif

/// <summary>
/// Generates raw I/O DTOs, invariant marshaling gates, and checked port wrappers for <c>[InboundPort]</c> methods.
/// </summary>
#if VERIFIABLE_ANALYZERS
// The analyzers compile this file too, to replay the generator on the whole compilation (#354, #355): there it is no
// generator the compiler loads, only one ContractMetadataAuthorAnalyzer runs.
internal sealed class InboundPortGenerator : IIncrementalGenerator
#else
[Generator(LanguageNames.CSharp)]
public sealed class InboundPortGenerator : IIncrementalGenerator
#endif
{
    private readonly struct EquatableArray<T>(ImmutableArray<T> array) : IEquatable<EquatableArray<T>>, IReadOnlyList<T>
        where T : IEquatable<T>
    {
        public static readonly EquatableArray<T> Empty = new(ImmutableArray<T>.Empty);

        private readonly ImmutableArray<T> _array = array.IsDefault ? ImmutableArray<T>.Empty : array;

        public int Count => _array.Length;

        public T this[int index] => _array[index];

        public bool Equals(EquatableArray<T> other)
        {
            if (_array.Length != other._array.Length)
            {
                return false;
            }

            for (var i = 0; i < _array.Length; i++)
            {
                if (!EqualityComparer<T>.Default.Equals(_array[i], other._array[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = _array.Length;
                for (var i = 0; i < _array.Length; i++)
                {
                    hash = (hash * 397) ^ (_array[i]?.GetHashCode() ?? 0);
                }

                return hash;
            }
        }

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_array).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed record EquatableString(string Value) : IEquatable<EquatableString>
    {
        public static implicit operator string(EquatableString s) => s.Value;
        public static implicit operator EquatableString(string s) => new(s);
        public override string ToString() => Value;
    }

    private enum TypeShapeKind
    {
        ScalarOrKnownBcl,
        String,
        Enum,
        Constrained,
        NullableValue,
        NullableReference,
        Collection,
        ReadOnlyMemory,
        Composite,
        ClosedUnion,
        Result
    }

    private sealed record TypeShapeModel(
        TypeShapeKind Kind,
        string TargetGlobalName,
        string ShortName,
        string CollectionKind,
        string RawTypeName,
        string RawDefaultInitializer,
        bool IsNullableValueInRaw,
        bool IsNonDefault,
        string GateGlobalName,
        TypeShapeModel? ElementOrKeyType,
        TypeShapeModel? ValueType,
        TypeShapeModel? InnerType);

    private sealed record DomainMemberModel(
        string Name,
        TypeShapeModel Type);

    private sealed record InvariantModel(
        string Name,
        bool IsMethod,
        string? Description);

    private sealed record UnionCaseModel(
        string CaseName,
        string CaseTargetGlobalName,
        string CaseGateGlobalName,
        string CaseRawGlobalName);

    private sealed record GateModel(
        string TargetGlobalName,
        string HintName,
        string Namespace,
        string ShortName,
        string RawShortName,
        string GateShortName,
        bool IsClosedUnion,
        bool IsFrameworkValue,
        EquatableArray<DomainMemberModel> ConstructorMembers,
        EquatableArray<DomainMemberModel> InitMembers,
        EquatableArray<UnionCaseModel> UnionCases,
        EquatableArray<InvariantModel> InvariantMembers,
        EquatableArray<EquatableString> UsingDirectives);

    private sealed record RequiresClauseModel(
        string ExpressionText,
        string EvaluationExpression,
        string? Because);

    private sealed record PortMethodModel(
        string Name,
        string ReturnGlobalName,
        bool IsStatic,
        EquatableArray<DomainMemberModel> Parameters,
        EquatableArray<RequiresClauseModel> LeadingRequires);

    private sealed record PortClassModel(
        string DeclaringGlobalName,
        string HintName,
        string Namespace,
        string PortClassName,
        string AccessibilityKeyword,
        EquatableArray<EquatableString> UsingDirectives,
        EquatableArray<PortMethodModel> Methods);

    private sealed record PortTransformResult(
        string DeclaringGlobalName,
        string PortHintName,
        string Namespace,
        string PortClassName,
        string AccessibilityKeyword,
        EquatableArray<EquatableString> UsingDirectives,
        PortMethodModel Method,
        EquatableArray<GateModel> Gates,
        EquatableArray<Diagnostic> Refusals);

    /// <summary>What one parameter's type walk has found: its gates, and the parts no port can carry.</summary>
    private sealed class Walk(Dictionary<string, GateModel> gates, HashSet<ITypeSymbol> visiting, Compilation compilation)
    {
        public Compilation Compilation { get; } = compilation;

        public Dictionary<string, GateModel> Gates { get; } = gates;

        public HashSet<ITypeSymbol> Visiting { get; } = visiting;

        public string Path { get; set; } = string.Empty;

        public List<string> Refusals { get; } = [];

        private int _larger;

        /// <summary>
        /// Starts on the parts of <paramref name="type"/>: false where it is on the path, or grows as it nests and so has
        /// no last gate (#366), which is refused.
        /// </summary>
        public bool Enters(INamedTypeSymbol type)
        {
            if (Visiting.Contains(type))
            {
                return false;
            }

            if (!RuledShape.GrowsPastTheWalk(type, Visiting, ref _larger))
            {
                return Visiting.Add(type);
            }

            var why = $"a port cannot carry it, so input would be lost or passed unchecked. {RuledShape.ToldOfGrowth(type, Visiting)}";
            if (!Refusals.Contains(why))
            {
                Refusals.Add(why);
            }

            return false;
        }
    }

    /// <summary>Where one value is marshaled: the raw expression, its field path, and the variable that takes it.</summary>
    private sealed record Site(string Indent, string Raw, string Path, string Member, string Target);

    /// <summary>One side of a <c>Result</c>: its member, the other one, and how the result is built from it.</summary>
    private sealed record Side(string Name, string Other, TypeShapeModel Payload, string Factory, string Adjective, string OtherFlag);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var portTransforms = context.SyntaxProvider.ForAttributeWithMetadataName(
                TypeRefHelper.InboundPortAttributeMetadataName,
                predicate: static (node, _) => node is MethodDeclarationSyntax,
                transform: static (ctx, _) => TransformMethod(ctx))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        context.RegisterSourceOutput(
            portTransforms.SelectMany(static (result, _) => result.Refusals),
            static (spc, refusal) => spc.ReportDiagnostic(refusal));

        var carried = portTransforms.Where(static result => result.Refusals.Count == 0);

        var gates = carried
            .Collect()
            .SelectMany(static (results, _) => DeduplicateAndSortGates(results));

        context.RegisterSourceOutput(gates, static (spc, gate) => spc.AddSource(gate.HintName, GateSource(gate)));
        // Worked out in a step of its own: it reads the compilation, and its files change only when their text does.
        context.RegisterSourceOutput(
            gates.Collect().Combine(context.CompilationProvider).SelectMany(static (t, cancellationToken) => DtoRecords(t.Left, t.Right, cancellationToken)),
            static (spc, record) => spc.AddSource(record.HintName, record.Source));

        var portClasses = carried
            .Collect()
            .SelectMany(static (results, _) => GroupAndSortPortClasses(results));

        context.RegisterSourceOutput(portClasses, static (spc, portClass) => EmitPortClassFile(spc, portClass));
    }

    private static PortTransformResult? TransformMethod(GeneratorAttributeSyntaxContext context)
    {
        // Only the Verifiable.Contracts assembly's attribute: a look-alike declared elsewhere generates nothing (#250).
        if (context.TargetSymbol is not IMethodSymbol method || method.ContainingType is not { } declaringType ||
            !context.Attributes.Any(a => Verifiable.Shared.CheckedCodeRules.IsContracts(a.AttributeClass)))
        {
            return null;
        }

        var usings = TypeRefHelper.CollectUsings(context.TargetNode.SyntaxTree);
        var discoveredGates = new Dictionary<string, GateModel>(StringComparer.Ordinal);
        var refusals = ImmutableArray.CreateBuilder<Diagnostic>();
        var paramModels = BuildParameters(method, context.SemanticModel.Compilation, usings, discoveredGates, refusals);

        var requiresExprs = TypeRefHelper.GetLeadingSpecRequiresExpressions(method);
        var requiresModels = ImmutableArray.CreateBuilder<RequiresClauseModel>(requiresExprs.Count);
        if (requiresExprs.Count > 0)
        {
            var instanceMemberNames = new HashSet<string>(
                declaringType.GetMembers()
                    .Where(m => !m.IsStatic)
                    .Select(m => m.Name),
                StringComparer.Ordinal);

            foreach (var (reqExpr, because) in requiresExprs)
            {
                var reqText = reqExpr.ToString();
                var evalExpr = method.IsStatic
                    ? reqText
                    : PredicateHelper.QualifyMembers(reqExpr, "__ver_instance", instanceMemberNames);
                requiresModels.Add(new RequiresClauseModel(reqText, evalExpr, because));
            }
        }

        var methodModel = new PortMethodModel(
            method.Name,
            method.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier)),
            method.IsStatic,
            new EquatableArray<DomainMemberModel>(paramModels),
            new EquatableArray<RequiresClauseModel>(requiresModels.ToImmutable()));

        var ns = TypeRefHelper.GetNamespace(declaringType);
        var portClassName = declaringType.Name + "Port";
        var portHintName = TypeRefHelper.SanitizeHintName(
            string.IsNullOrEmpty(ns) ? portClassName : $"{ns}.{portClassName}") + ".InboundPort.g.cs";
        var accessibility = declaringType.DeclaredAccessibility == Accessibility.Internal ? "internal" : "public";

        var gateBuilder = ImmutableArray.CreateBuilder<GateModel>(discoveredGates.Count);
        foreach (var g in discoveredGates.Values.OrderBy(static g => g.TargetGlobalName, StringComparer.Ordinal))
        {
            gateBuilder.Add(g);
        }

        var eqUsings = ToEquatableStrings(usings);
        return new PortTransformResult(
            TypeRefHelper.ToGlobalTypeName(declaringType),
            portHintName,
            ns,
            portClassName,
            accessibility,
            eqUsings,
            methodModel,
            new EquatableArray<GateModel>(gateBuilder.ToImmutable()),
            new EquatableArray<Diagnostic>(refusals.ToImmutable()));
    }

    private static ImmutableArray<DomainMemberModel> BuildParameters(
        IMethodSymbol method,
        Compilation compilation,
        IReadOnlyList<string> usings,
        Dictionary<string, GateModel> discoveredGates,
        ImmutableArray<Diagnostic>.Builder refusals)
    {
        var models = ImmutableArray.CreateBuilder<DomainMemberModel>(method.Parameters.Length);
        foreach (var p in method.Parameters)
        {
            var gates = new Dictionary<string, GateModel>(StringComparer.Ordinal);
            var visiting = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var walk = new Walk(gates, visiting, compilation) { Path = p.Name };
            var isNonDefault = TypeRefHelper.HasNonDefaultAttribute(p);
            var shape = BuildTypeShapeModel(p.Type, forCollectionItem: false, isNonDefault, usings, walk);
            models.Add(new DomainMemberModel(p.Name, shape));
            if (p.RefKind is not (RefKind.None or RefKind.In))
            {
                walk.Refusals.Add($"`{p.Name}` is passed by reference, and a port cannot hand a value back. Fix: take `{p.Name}` by value and return the new value");
            }

            foreach (var gate in gates.Where(g => !discoveredGates.ContainsKey(g.Key)))
            {
                discoveredGates.Add(gate.Key, gate.Value);
            }

            foreach (var refusal in walk.Refusals)
            {
                refusals.Add(Diagnostic.Create(
                    GeneratorDescriptors.UnsupportedPortParameter,
                    p.Locations.FirstOrDefault(),
                    $"`{method.ContainingType.Name}.{method.Name}` gets no port: {refusal}."));
            }
        }

        return models.ToImmutable();
    }

    private static ImmutableArray<GateModel> DeduplicateAndSortGates(ImmutableArray<PortTransformResult> results)
    {
        if (results.IsDefaultOrEmpty)
        {
            return ImmutableArray<GateModel>.Empty;
        }

        var byTarget = new Dictionary<string, GateModel>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            foreach (var gate in result.Gates)
            {
                if (!byTarget.ContainsKey(gate.TargetGlobalName))
                {
                    byTarget[gate.TargetGlobalName] = gate;
                }
            }
        }

        return byTarget.Values
            .OrderBy(static g => g.TargetGlobalName, StringComparer.Ordinal)
            .ToImmutableArray();
    }

    private static ImmutableArray<PortClassModel> GroupAndSortPortClasses(ImmutableArray<PortTransformResult> results)
    {
        if (results.IsDefaultOrEmpty)
        {
            return ImmutableArray<PortClassModel>.Empty;
        }

        var grouped = results
            .GroupBy(static r => r.DeclaringGlobalName, StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.Ordinal);

        var builder = ImmutableArray.CreateBuilder<PortClassModel>();
        foreach (var group in grouped)
        {
            var first = group.First();
            var mergedUsings = group
                .SelectMany(static r => r.UsingDirectives)
                .Select(static u => u.Value)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static u => u, StringComparer.Ordinal)
                .Select(static u => new EquatableString(u))
                .ToImmutableArray();

            var methods = group
                .Select(static r => r.Method)
                .ToImmutableArray();

            builder.Add(new PortClassModel(
                first.DeclaringGlobalName,
                first.PortHintName,
                first.Namespace,
                first.PortClassName,
                first.AccessibilityKeyword,
                new EquatableArray<EquatableString>(mergedUsings),
                new EquatableArray<PortMethodModel>(methods)));
        }

        return builder.ToImmutable();
    }

    private static TypeShapeModel BuildTypeShapeModel(
        ITypeSymbol type,
        bool forCollectionItem,
        bool isNonDefault,
        IReadOnlyList<string> usings,
        Walk walk)
    {
        if (RefusedOrResult(type, forCollectionItem, usings, walk) is { } decided)
        {
            return decided;
        }

        var targetGlobal = TypeRefHelper.ToAnnotatedName(type);

        if (type is INamedTypeSymbol nullableNamed &&
            nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            nullableNamed.TypeArguments.Length == 1)
        {
            return BuildNullableValueShape(nullableNamed, usings, walk);
        }

        if (TypeRefHelper.TryGetConstrainedUnderlyingType(type, out var underlying) && underlying is not null)
        {
            var isString = underlying.SpecialType == SpecialType.System_String;
            var raw = isString
                ? (forCollectionItem ? "string" : "string?")
                : TypeRefHelper.ToGlobalTypeName(underlying);
            return new TypeShapeModel(
                TypeShapeKind.Constrained,
                targetGlobal,
                type.Name,
                string.Empty,
                raw,
                string.Empty,
                IsNullableValueInRaw: underlying.IsValueType,
                IsNonDefault: isNonDefault,
                GateGlobalName: string.Empty,
                ElementOrKeyType: null,
                ValueType: null,
                InnerType: null);
        }

        var isNullableRef = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;

        if (type.SpecialType == SpecialType.System_String)
        {
            return BuildStringShape(isNullableRef, forCollectionItem, isNonDefault);
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return new TypeShapeModel(
                TypeShapeKind.Enum,
                targetGlobal,
                type.Name,
                string.Empty,
                targetGlobal,
                string.Empty,
                IsNullableValueInRaw: true,
                IsNonDefault: isNonDefault,
                GateGlobalName: string.Empty,
                ElementOrKeyType: null,
                ValueType: null,
                InnerType: null);
        }

        if (TypeRefHelper.IsScalarOrKnownBclType(type))
        {
            return new TypeShapeModel(
                TypeShapeKind.ScalarOrKnownBcl,
                targetGlobal,
                type.Name,
                string.Empty,
                targetGlobal,
                string.Empty,
                IsNullableValueInRaw: type.IsValueType,
                IsNonDefault: isNonDefault,
                GateGlobalName: string.Empty,
                ElementOrKeyType: null,
                ValueType: null,
                InnerType: null);
        }

        if (TypeRefHelper.IsReadOnlyMemory(type, out var memElem) && memElem is not null)
        {
            var elemModel = BuildPart(memElem, "[]", usings, walk);
            var isChar = memElem.SpecialType == SpecialType.System_Char;
            var raw = isChar
                ? (forCollectionItem ? "string" : "string?")
                : $"global::System.Collections.Generic.List<{elemModel.RawTypeName}>?";
            var defaultInit = isChar ? string.Empty : " = new();";
            return new TypeShapeModel(
                TypeShapeKind.ReadOnlyMemory,
                targetGlobal,
                type.Name,
                string.Empty,
                raw,
                defaultInit,
                IsNullableValueInRaw: false,
                IsNonDefault: isNonDefault,
                GateGlobalName: string.Empty,
                ElementOrKeyType: elemModel,
                ValueType: null,
                InnerType: elemModel);
        }

        if (TypeRefHelper.IsImmutableCollection(type, out var kind, out var elemOrKey, out var valType) && elemOrKey is not null)
        {
            var elemModel = BuildPart(elemOrKey, valType is null ? "[]" : ".Key", usings, walk);
            var valModel = valType is not null
                ? BuildPart(valType, ".Value", usings, walk)
                : null;
            var isDict = valModel is not null;
            var raw = isDict
                ? $"global::System.Collections.Generic.Dictionary<{elemModel.RawTypeName}, {valModel!.RawTypeName}>?"
                : $"global::System.Collections.Generic.List<{elemModel.RawTypeName}>?";

            var nonNullColGlobal = TypeRefHelper.ToAnnotatedName(type);
            var colModel = new TypeShapeModel(
                TypeShapeKind.Collection,
                nonNullColGlobal,
                type.Name,
                kind,
                raw,
                " = new();",
                IsNullableValueInRaw: false,
                IsNonDefault: isNonDefault || !isNullableRef,
                GateGlobalName: string.Empty,
                ElementOrKeyType: elemModel,
                ValueType: valModel,
                InnerType: null);

            if (isNullableRef && !isNonDefault)
            {
                return new TypeShapeModel(
                    TypeShapeKind.NullableReference,
                    nonNullColGlobal + "?",
                    type.Name,
                    kind,
                    raw,
                    string.Empty,
                    IsNullableValueInRaw: false,
                    IsNonDefault: false,
                    GateGlobalName: string.Empty,
                    ElementOrKeyType: null,
                    ValueType: null,
                    InnerType: colModel);
            }

            return colModel;
        }

        if (type is INamedTypeSymbol named)
        {
            var nonNullNamed = (INamedTypeSymbol)named.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            var nonNullGlobal = TypeRefHelper.ToAnnotatedName(nonNullNamed);
            var gateGlobal = GetGateGlobalName(nonNullNamed);
            var rawGlobal = GetRawGlobalName(nonNullNamed);
            var isClosedUnion = TypeRefHelper.TryGetClosedUnionCases(nonNullNamed, out var unionCases);

            if (!walk.Gates.ContainsKey(nonNullGlobal) && walk.Enters(nonNullNamed))
            {
                try
                {
                    var gateModel = BuildGateModel(nonNullNamed, isClosedUnion, unionCases, usings, walk);
                    walk.Gates[nonNullGlobal] = gateModel;
                }
                finally
                {
                    walk.Visiting.Remove(nonNullNamed);
                }
            }

            var rawProp = rawGlobal + (forCollectionItem && !isNullableRef ? string.Empty : "?");
            var coreComposite = new TypeShapeModel(
                isClosedUnion ? TypeShapeKind.ClosedUnion : TypeShapeKind.Composite,
                nonNullGlobal,
                nonNullNamed.Name,
                string.Empty,
                rawProp,
                string.Empty,
                IsNullableValueInRaw: false,
                IsNonDefault: isNonDefault,
                GateGlobalName: gateGlobal,
                ElementOrKeyType: null,
                ValueType: null,
                InnerType: null);

            if (isNullableRef)
            {
                return new TypeShapeModel(
                    TypeShapeKind.NullableReference,
                    nonNullGlobal + "?",
                    nonNullNamed.Name,
                    string.Empty,
                    rawGlobal + "?",
                    string.Empty,
                    IsNullableValueInRaw: false,
                    IsNonDefault: false,
                    GateGlobalName: gateGlobal,
                    ElementOrKeyType: null,
                    ValueType: null,
                    InnerType: coreComposite);
            }

            return coreComposite;
        }

        return new TypeShapeModel(
            TypeShapeKind.ScalarOrKnownBcl,
            targetGlobal,
            type.Name,
            string.Empty,
            targetGlobal,
            string.Empty,
            IsNullableValueInRaw: type.IsValueType,
            IsNonDefault: isNonDefault,
            GateGlobalName: string.Empty,
            ElementOrKeyType: null,
            ValueType: null,
            InnerType: null);
    }

    private static TypeShapeModel? RefusedOrResult(ITypeSymbol type, bool forCollectionItem, IReadOnlyList<string> usings, Walk walk)
    {
        if (PortTypeRules.WhyNotCarried(type, walk.Compilation) is { } why)
        {
            return Refused(walk, type, why);
        }

        return PortTypeRules.IsResult(type) ? BuildResultShape((INamedTypeSymbol)type, forCollectionItem, usings, walk) : null;
    }

    private static TypeShapeModel BuildNullableValueShape(INamedTypeSymbol type, IReadOnlyList<string> usings, Walk walk)
    {
        var inner = BuildTypeShapeModel(type.TypeArguments[0], forCollectionItem: false, isNonDefault: false, usings, walk);
        return new TypeShapeModel(
            TypeShapeKind.NullableValue,
            TypeRefHelper.ToAnnotatedName(type),
            type.Name,
            string.Empty,
            OrNull(inner.RawTypeName),
            string.Empty,
            IsNullableValueInRaw: false,
            IsNonDefault: false,
            GateGlobalName: string.Empty,
            ElementOrKeyType: null,
            ValueType: null,
            InnerType: inner);
    }

    private static TypeShapeModel BuildStringShape(bool isNullableRef, bool forCollectionItem, bool isNonDefault)
    {
        var raw = isNullableRef
            ? "string?"
            : (forCollectionItem ? "string" : "string?");
        if (isNullableRef)
        {
            var nonNullInner = new TypeShapeModel(
                TypeShapeKind.String,
                "string",
                "String",
                string.Empty,
                raw,
                string.Empty,
                IsNullableValueInRaw: false,
                IsNonDefault: false,
                GateGlobalName: string.Empty,
                ElementOrKeyType: null,
                ValueType: null,
                InnerType: null);
            return new TypeShapeModel(
                TypeShapeKind.NullableReference,
                "string?",
                "String",
                string.Empty,
                raw,
                string.Empty,
                IsNullableValueInRaw: false,
                IsNonDefault: false,
                GateGlobalName: string.Empty,
                ElementOrKeyType: null,
                ValueType: null,
                InnerType: nonNullInner);
        }

        return new TypeShapeModel(
            TypeShapeKind.String,
            "string",
            "String",
            string.Empty,
            raw,
            string.Empty,
            IsNullableValueInRaw: false,
            IsNonDefault: isNonDefault,
            GateGlobalName: string.Empty,
            ElementOrKeyType: null,
            ValueType: null,
            InnerType: null);
    }

    private static TypeShapeModel BuildMember(ITypeSymbol type, string suffix, bool isNonDefault, IReadOnlyList<string> usings, Walk walk)
    {
        var outer = walk.Path;
        walk.Path = outer + suffix;
        var shape = BuildTypeShapeModel(type, forCollectionItem: false, isNonDefault, usings, walk);
        walk.Path = outer;
        return shape;
    }

    /// <summary>The shape of a part of a value, whose refusals name it by <paramref name="suffix"/>.</summary>
    private static TypeShapeModel BuildPart(ITypeSymbol type, string suffix, IReadOnlyList<string> usings, Walk walk)
    {
        var outer = walk.Path;
        walk.Path = outer + suffix;
        var shape = BuildTypeShapeModel(type, forCollectionItem: suffix is "[]" or ".Key" or ".Value", isNonDefault: false, usings, walk);
        walk.Path = outer;
        return shape;
    }

    /// <summary>A part no port carries. The method it belongs to gets no port, so the shape is never written.</summary>
    private static TypeShapeModel Refused(Walk walk, ITypeSymbol type, string why)
    {
        walk.Refusals.Add($"a port cannot carry `{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}` (at `{walk.Path}`), so input would be lost or passed unchecked. Fix: {why}");
        return new TypeShapeModel(
            TypeShapeKind.ScalarOrKnownBcl, "object", type.Name, string.Empty, "object", string.Empty,
            IsNullableValueInRaw: false, IsNonDefault: false, GateGlobalName: string.Empty,
            ElementOrKeyType: null, ValueType: null, InnerType: null);
    }

    /// <summary>A <c>Result</c>: its value and its error are marshaled like any other value.</summary>
    private static TypeShapeModel BuildResultShape(INamedTypeSymbol result, bool forCollectionItem, IReadOnlyList<string> usings, Walk walk)
    {
        var outer = walk.Path;
        walk.Path = outer + ".Value";
        var value = BuildTypeShapeModel(result.TypeArguments[0], forCollectionItem: false, isNonDefault: false, usings, walk);
        walk.Path = outer + ".Error";
        var error = BuildTypeShapeModel(result.TypeArguments[1], forCollectionItem: false, isNonDefault: false, usings, walk);
        walk.Path = outer;

        var raw = $"global::Verifiable.Contracts.RawResult<{OrNull(value.RawTypeName)}, {OrNull(error.RawTypeName)}>";
        return new TypeShapeModel(
            TypeShapeKind.Result,
            TypeRefHelper.ToAnnotatedName(result),
            result.Name,
            string.Empty,
            forCollectionItem ? raw : raw + "?",
            string.Empty,
            IsNullableValueInRaw: false,
            IsNonDefault: false,
            GateGlobalName: string.Empty,
            ElementOrKeyType: value,
            ValueType: error,
            InnerType: null);
    }

    private static string OrNull(string rawTypeName) =>
        rawTypeName.EndsWith("?", StringComparison.Ordinal) ? rawTypeName : rawTypeName + "?";

    private static GateModel BuildGateModel(
        INamedTypeSymbol symbol,
        bool isClosedUnion,
        ImmutableArray<INamedTypeSymbol> unionCases,
        IReadOnlyList<string> baseUsings,
        Walk walk)
    {
        if (TypeRefHelper.WireOf(symbol) is { Kind: TypeRefHelper.WireKind.Parts } wire)
        {
            return BuildPartsGate(symbol, wire.Parts, baseUsings, walk);
        }

        var mergedUsings = baseUsings.ToList();
        foreach (var loc in symbol.Locations)
        {
            if (loc.IsInSource && loc.SourceTree is { } st)
            {
                mergedUsings.AddRange(TypeRefHelper.CollectUsings(st));
            }
        }
        var distinctUsings = mergedUsings.Distinct(StringComparer.Ordinal).OrderBy(static u => u, StringComparer.Ordinal).ToList();

        var ns = TypeRefHelper.GetNamespace(symbol);
        var rawShortName = GetRawTypeShortName(symbol);
        var gateShortName = GetGateShortName(symbol);
        var targetGlobal = TypeRefHelper.ToAnnotatedName(symbol);
        var hintName = GetGateHintName(symbol);

        var invariants = TypeRefHelper.GetInvariantMembers(symbol)
            .Select(static i => new InvariantModel(i.Name, i.IsMethod, i.Description))
            .ToImmutableArray();

        if (isClosedUnion)
        {
            var caseModels = BuildUnionCases(unionCases, distinctUsings, walk);

            return new GateModel(
                targetGlobal,
                hintName,
                ns,
                symbol.Name,
                rawShortName,
                gateShortName,
                IsClosedUnion: true,
                IsFrameworkValue: false,
                EquatableArray<DomainMemberModel>.Empty,
                EquatableArray<DomainMemberModel>.Empty,
                new EquatableArray<UnionCaseModel>(caseModels),
                new EquatableArray<InvariantModel>(invariants),
                ToEquatableStrings(distinctUsings));
        }

        var props = PortTypeRules.PublicProperties(symbol);

        var inputProps = props
            .Where(p => !TypeRefHelper.HasGhostAttribute(p) && !TypeRefHelper.HasInvariantAttribute(p))
            .ToList();

        var propByName = new Dictionary<string, IPropertySymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in inputProps)
        {
            propByName[p.Name] = p;
        }

        var bestCtor = PortTypeRules.ChosenConstructor(symbol);

        var ctorMembers = ImmutableArray.CreateBuilder<DomainMemberModel>();
        var matchedPropNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (bestCtor is not null)
        {
            foreach (var p in bestCtor.Parameters)
            {
                var propName = propByName.TryGetValue(p.Name, out var matchedProp)
                    ? matchedProp.Name
                    : ToPascalCase(p.Name);
                matchedPropNames.Add(propName);
                matchedPropNames.Add(p.Name);

                var isNonDefault = TypeRefHelper.HasNonDefaultAttribute(p) ||
                    (matchedProp is not null && TypeRefHelper.HasNonDefaultAttribute(matchedProp));
                var shape = BuildMember(p.Type, "." + propName, isNonDefault, distinctUsings, walk);
                ctorMembers.Add(new DomainMemberModel(propName, shape));
            }
        }

        var initMembers = ImmutableArray.CreateBuilder<DomainMemberModel>();
        foreach (var p in inputProps)
        {
            if (matchedPropNames.Contains(p.Name))
            {
                continue;
            }

            if (p.SetMethod is { DeclaredAccessibility: Accessibility.Public })
            {
                var isNonDefault = TypeRefHelper.HasNonDefaultAttribute(p);
                var shape = BuildMember(p.Type, "." + p.Name, isNonDefault, distinctUsings, walk);
                initMembers.Add(new DomainMemberModel(p.Name, shape));
            }
        }

        return new GateModel(
            targetGlobal,
            hintName,
            ns,
            symbol.Name,
            rawShortName,
            gateShortName,
            IsClosedUnion: false,
            IsFrameworkValue: false,
            new EquatableArray<DomainMemberModel>(ctorMembers.ToImmutable()),
            new EquatableArray<DomainMemberModel>(initMembers.ToImmutable()),
            EquatableArray<UnionCaseModel>.Empty,
            new EquatableArray<InvariantModel>(invariants),
            ToEquatableStrings(distinctUsings));
    }

    /// <summary>The gate of a .NET value: its raw form is the members of its row, given back to its constructor.</summary>
    private static GateModel BuildPartsGate(INamedTypeSymbol symbol, ImmutableArray<string> parts, IReadOnlyList<string> usings, Walk walk)
    {
        var members = parts
            .Select(name => new DomainMemberModel(name, BuildMember(TypeOfMember(symbol, name), "." + name, isNonDefault: false, usings, walk)))
            .ToImmutableArray();
        return new GateModel(
            TypeRefHelper.ToAnnotatedName(symbol),
            GetGateHintName(symbol),
            TypeRefHelper.GetNamespace(symbol),
            symbol.Name,
            GetRawTypeShortName(symbol),
            GetGateShortName(symbol),
            IsClosedUnion: false,
            IsFrameworkValue: true,
            new EquatableArray<DomainMemberModel>(members),
            EquatableArray<DomainMemberModel>.Empty,
            EquatableArray<UnionCaseModel>.Empty,
            EquatableArray<InvariantModel>.Empty,
            ToEquatableStrings(usings));
    }

    private static ITypeSymbol TypeOfMember(INamedTypeSymbol symbol, string name) =>
        symbol.GetMembers(name).First(static m => m is IPropertySymbol or IFieldSymbol) switch
        {
            IPropertySymbol property => property.Type,
            var field => ((IFieldSymbol)field).Type,
        };

    private static string GetGateHintName(INamedTypeSymbol symbol)
    {
        var ns = TypeRefHelper.GetNamespace(symbol);
        var name = GetQualifiedShortName(symbol);
        return TypeRefHelper.SanitizeHintName(string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}") + ".Gate.g.cs";
    }

    private static ImmutableArray<UnionCaseModel> BuildUnionCases(
        ImmutableArray<INamedTypeSymbol> unionCases,
        IReadOnlyList<string> usings,
        Walk walk)
    {
        var models = ImmutableArray.CreateBuilder<UnionCaseModel>(unionCases.Length);
        foreach (var c in unionCases)
        {
            var caseGlobal = TypeRefHelper.ToAnnotatedName(c);
            if (!walk.Gates.ContainsKey(caseGlobal) && walk.Enters(c))
            {
                var outer = walk.Path;
                walk.Path = outer + "." + c.Name;
                if (PortTypeRules.WhyNotCarried(c, walk.Compilation) is { } why)
                {
                    Refused(walk, c, why);
                }
                else
                {
                    walk.Gates[caseGlobal] = BuildGateModel(c, isClosedUnion: false, ImmutableArray<INamedTypeSymbol>.Empty, usings, walk);
                }

                walk.Path = outer;
                walk.Visiting.Remove(c);
            }

            models.Add(new UnionCaseModel(c.Name, caseGlobal, GetGateGlobalName(c), GetRawGlobalName(c)));
        }

        return models.ToImmutable();
    }

    private static EquatableArray<EquatableString> ToEquatableStrings(IEnumerable<string> items) =>
        new(items.Select(static s => new EquatableString(s)).ToImmutableArray());

    /// <summary>
    /// What each DTO's constructor leaves unset (#366), recorded as for a type the project wrote: without it a caller in
    /// another assembly takes the DTO as unknown (#364). The contract metadata generator does not see these files. Nothing
    /// else of them is recorded, so verified code still may not rely on them.
    /// </summary>
    private static ImmutableArray<(string HintName, string Source)> DtoRecords(
        ImmutableArray<GateModel> gates, Compilation compilation, System.Threading.CancellationToken cancellationToken)
    {
        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions ?? CSharpParseOptions.Default;
        var files = gates
            .Select(gate => (gate.HintName, Tree: CSharpSyntaxTree.ParseText(GateSource(gate), options, cancellationToken: cancellationToken)))
            .ToList();
        // A DTO names the DTOs of its parts, which other gate files declare.
        var withGates = compilation.AddSyntaxTrees(files.Select(static f => f.Tree));
        var records = ImmutableArray.CreateBuilder<(string HintName, string Source)>();
        foreach (var (hintName, tree) in files)
        {
            if (ContractMetadataGenerator.UnsetEntriesOf(withGates, tree, cancellationToken) is { } metadata)
            {
                var name = hintName.Substring(0, hintName.Length - ".g.cs".Length);
                records.Add((name + Verifiable.Shared.GeneratedCodeExemptions.MetadataHintSuffix, Verifiable.Shared.GeneratorOutputMarker.Stamp(metadata)));
            }
        }

        return records.ToImmutable();
    }

    private static string GateSource(GateModel shape)
    {
        var usings = new HashSet<string>(shape.UsingDirectives.Select(static u => u.Value), StringComparer.Ordinal)
        {
            "System",
            "System.Collections.Generic",
            "System.Collections.Immutable",
            "System.Linq",
            "Verifiable.Contracts"
        };

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable CS1591");
        foreach (var u in usings.OrderBy(static x => x, StringComparer.Ordinal))
        {
            sb.Append("using ").Append(u).AppendLine(";");
        }
        sb.AppendLine();

        var indent = string.Empty;
        if (!string.IsNullOrEmpty(shape.Namespace))
        {
            sb.Append("namespace ").Append(shape.Namespace).AppendLine();
            sb.AppendLine("{");
            indent = "    ";
        }

        if (shape.IsClosedUnion)
        {
            EmitClosedUnionGate(sb, indent, shape);
        }
        else
        {
            EmitCompositeGate(sb, indent, shape);
        }

        if (!string.IsNullOrEmpty(shape.Namespace))
        {
            sb.AppendLine("}");
        }

        return Verifiable.Shared.GeneratorOutputMarker.Stamp(sb.ToString());
    }

    private static void EmitClosedUnionGate(StringBuilder sb, string indent, GateModel shape)
    {
        sb.Append(indent).Append("public sealed class ").Append(shape.RawShortName).AppendLine();
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    public string? Kind { get; set; }");
        foreach (var c in shape.UnionCases)
        {
            sb.Append(indent).Append("    public ").Append(c.CaseRawGlobalName).Append("? ").Append(c.CaseName).AppendLine(" { get; set; }");
        }
        sb.Append(indent).AppendLine("}");
        sb.AppendLine();

        sb.Append(indent).Append("public static class ").Append(shape.GateShortName).AppendLine();
        sb.Append(indent).AppendLine("{");
        var b = indent + "    ";
        sb.Append(b).Append("public static global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .Append("> TryMarshal(").Append(shape.RawShortName).AppendLine("? raw, string path = \"\")");
        sb.Append(b).AppendLine("{");
        sb.Append(b).AppendLine("    var __ver_violations = new global::System.Collections.Generic.List<global::Verifiable.Contracts.ContractViolation>();");
        sb.Append(b).AppendLine("    var __ver_prefix = string.IsNullOrEmpty(path) ? string.Empty : path + \".\";");
        sb.Append(b).AppendLine("    if (raw is null)");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
            .Append("string.IsNullOrEmpty(path) ? ").Append(TypeRefHelper.EscapeStringLiteral(shape.ShortName))
            .Append(" : path, \"!= null\", \"Payload cannot be null.\"));")
            .AppendLine();
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();

        var caseNamesDistinctIgnoreCase = shape.UnionCases
            .Select(static c => c.CaseName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() == shape.UnionCases.Count;
        var cmp = caseNamesDistinctIgnoreCase
            ? "global::System.StringComparison.OrdinalIgnoreCase"
            : "global::System.StringComparison.Ordinal";

        sb.Append(b).Append("    ").Append(shape.TargetGlobalName).AppendLine("? candidate = null;");
        for (var i = 0; i < shape.UnionCases.Count; i++)
        {
            var c = shape.UnionCases[i];
            var branch = i == 0 ? "    if" : "    else if";
            sb.Append(b).Append(branch).Append(" (global::System.String.Equals(raw.Kind, ")
                .Append(TypeRefHelper.EscapeStringLiteral(c.CaseName)).Append(", ").Append(cmp).AppendLine("))");
            sb.Append(b).AppendLine("    {");
            sb.Append(b).Append("        var __ver_caseRes = ").Append(c.CaseGateGlobalName)
                .Append(".TryMarshal(raw.").Append(c.CaseName).Append(", __ver_prefix + ")
                .Append(TypeRefHelper.EscapeStringLiteral(c.CaseName)).AppendLine(");");
            sb.Append(b).AppendLine("        if (!__ver_caseRes.IsValid) __ver_violations.AddRange(__ver_caseRes.Violations);");
            sb.Append(b).AppendLine("        else candidate = __ver_caseRes.Value;");
            sb.Append(b).AppendLine("    }");
        }

        var expectedKinds = string.Join(", ", shape.UnionCases.Select(static c => c.CaseName));
        sb.Append(b).AppendLine("    else");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(__ver_prefix + \"Kind\", \"Kind\", $\"Unknown or missing union kind '{raw.Kind}' for ")
            .Append(shape.ShortName).Append(". Expected one of: ").Append(expectedKinds).AppendLine(".\"));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();

        sb.Append(b).AppendLine("    if (__ver_violations.Count > 0 || candidate is null)");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();

        EmitInvariantChecks(sb, b, shape);

        sb.AppendLine();
        sb.Append(b).AppendLine("    if (__ver_violations.Count > 0)");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();
        sb.Append(b).Append("    return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Ok(candidate);");
        sb.Append(b).AppendLine("}");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitCompositeGate(StringBuilder sb, string indent, GateModel shape)
    {
        var allInputMembers = shape.ConstructorMembers.Concat(shape.InitMembers).ToList();
        sb.Append(indent).Append("public sealed class ").Append(shape.RawShortName).AppendLine();
        sb.Append(indent).AppendLine("{");
        foreach (var m in allInputMembers)
        {
            sb.Append(indent).Append("    public ").Append(m.Type.RawTypeName).Append(' ').Append(m.Name)
                .Append(" { get; set; }").Append(m.Type.RawDefaultInitializer).AppendLine();
        }
        sb.Append(indent).AppendLine("}");
        sb.AppendLine();

        sb.Append(indent).Append("public static class ").Append(shape.GateShortName).AppendLine();
        sb.Append(indent).AppendLine("{");
        var b = indent + "    ";
        sb.Append(b).Append("public static global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .Append("> TryMarshal(").Append(shape.RawShortName).AppendLine("? raw, string path = \"\")");
        sb.Append(b).AppendLine("{");
        sb.Append(b).AppendLine("    var __ver_violations = new global::System.Collections.Generic.List<global::Verifiable.Contracts.ContractViolation>();");
        sb.Append(b).AppendLine("    var __ver_prefix = string.IsNullOrEmpty(path) ? string.Empty : path + \".\";");
        sb.Append(b).AppendLine("    if (raw is null)");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
            .Append("string.IsNullOrEmpty(path) ? ").Append(TypeRefHelper.EscapeStringLiteral(shape.ShortName))
            .Append(" : path, \"!= null\", \"Payload cannot be null.\"));")
            .AppendLine();
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();

        var counter = 0;
        var ctorVarNames = new List<string>();
        foreach (var m in shape.ConstructorMembers)
        {
            var varName = $"__ver_m_{counter++}";
            ctorVarNames.Add(varName);
            EmitMarshalExpression(
                sb,
                b + "    ",
                $"raw.{m.Name}",
                m.Type,
                $"__ver_prefix + {TypeRefHelper.EscapeStringLiteral(m.Name)}",
                m.Name,
                varName,
                ref counter);
        }

        var initAssignments = new List<(string PropName, string VarName)>();
        foreach (var m in shape.InitMembers)
        {
            var varName = $"__ver_m_{counter++}";
            initAssignments.Add((m.Name, varName));
            EmitMarshalExpression(
                sb,
                b + "    ",
                $"raw.{m.Name}",
                m.Type,
                $"__ver_prefix + {TypeRefHelper.EscapeStringLiteral(m.Name)}",
                m.Name,
                varName,
                ref counter);
        }

        sb.AppendLine();
        sb.Append(b).AppendLine("    if (__ver_violations.Count > 0)");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();

        var creation = $"new {shape.TargetGlobalName}({string.Join(", ", ctorVarNames)})";
        if (initAssignments.Count > 0)
        {
            creation += " { " + string.Join(", ", initAssignments.Select(a => $"{a.PropName} = {a.VarName}")) + " }";
        }

        EmitCandidate(sb, b, shape, creation);

        EmitInvariantChecks(sb, b, shape);

        sb.AppendLine();
        sb.Append(b).AppendLine("    if (__ver_violations.Count > 0)");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
        sb.AppendLine();
        sb.Append(b).Append("    return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Ok(candidate);");
        sb.Append(b).AppendLine("}");
        sb.Append(indent).AppendLine("}");
    }

    /// <summary>
    /// The value the gate builds. A type with a rule may refuse it in its constructor (its construction check, #366):
    /// that is a violation of the input, reported like a broken rule, not a failure of the gate.
    /// </summary>
    private static void EmitCandidate(StringBuilder sb, string b, GateModel shape, string creation)
    {
        if (shape.InvariantMembers.Count == 0 && !shape.IsFrameworkValue)
        {
            sb.Append(b).Append("    var candidate = ").Append(creation).AppendLine(";");
            return;
        }

        sb.Append(b).Append("    ").Append(shape.TargetGlobalName).AppendLine(" candidate;");
        sb.Append(b).AppendLine("    try");
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        candidate = ").Append(creation).AppendLine(";");
        sb.Append(b).AppendLine("    }");
        var filter = shape.IsFrameworkValue ? string.Empty : " when (__ver_refused.Data[\"Verifiable.Rule\"] is string)";
        var rule = shape.IsFrameworkValue ? "\"valid\"" : "(string)__ver_refused.Data[\"Verifiable.Rule\"]!";
        sb.Append(b).Append("    catch (global::System.ArgumentException __ver_refused)").AppendLine(filter);
        sb.Append(b).AppendLine("    {");
        sb.Append(b).Append("        __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(string.IsNullOrEmpty(path) ? ")
            .Append(TypeRefHelper.EscapeStringLiteral(shape.ShortName))
            .Append(" : path, ").Append(rule).AppendLine(", __ver_refused.Message));");
        sb.Append(b).Append("        return global::Verifiable.Contracts.MarshalResult<").Append(shape.TargetGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("    }");
    }

    private static void EmitInvariantChecks(StringBuilder sb, string b, GateModel shape)
    {
        foreach (var inv in shape.InvariantMembers)
        {
            var checkExpr = inv.IsMethod ? $"candidate.{inv.Name}()" : $"candidate.{inv.Name}";
            var invPath = $"string.IsNullOrEmpty(path) ? {TypeRefHelper.EscapeStringLiteral(shape.ShortName)} : path";
            var invLit = TypeRefHelper.EscapeStringLiteral(inv.Name);
            var invText = !string.IsNullOrWhiteSpace(inv.Description)
                ? $"Invariant '{inv.Name}' failed on {shape.ShortName}: {inv.Description!.Trim()}"
                : $"Invariant '{inv.Name}' failed on {shape.ShortName}.";
            var invMsg = TypeRefHelper.EscapeStringLiteral(invText);
            sb.Append(b).Append("    if (!").Append(checkExpr).AppendLine(")");
            sb.Append(b).AppendLine("    {");
            sb.Append(b).Append("        __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                .Append(invPath).Append(", ").Append(invLit).Append(", ").Append(invMsg).AppendLine("));");
            sb.Append(b).AppendLine("    }");
        }
    }

    private static void EmitPortClassFile(SourceProductionContext spc, PortClassModel portClass)
    {
        var usings = new HashSet<string>(portClass.UsingDirectives.Select(static u => u.Value), StringComparer.Ordinal)
        {
            "System",
            "System.Collections.Generic",
            "System.Collections.Immutable",
            "System.Linq",
            "Verifiable.Contracts"
        };

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated />");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("#pragma warning disable CS1591");
        foreach (var u in usings.OrderBy(static x => x, StringComparer.Ordinal))
        {
            sb.Append("using ").Append(u).AppendLine(";");
        }
        sb.AppendLine();

        var indent = string.Empty;
        if (!string.IsNullOrEmpty(portClass.Namespace))
        {
            sb.Append("namespace ").Append(portClass.Namespace).AppendLine();
            sb.AppendLine("{");
            indent = "    ";
        }

        sb.Append(indent).Append(portClass.AccessibilityKeyword).Append(" static partial class ").AppendLine(portClass.PortClassName);
        sb.Append(indent).AppendLine("{");
        var mIndent = indent + "    ";

        for (var idx = 0; idx < portClass.Methods.Count; idx++)
        {
            if (idx > 0) sb.AppendLine();
            EmitPortMethod(sb, mIndent, portClass.DeclaringGlobalName, portClass.Methods[idx]);
        }

        sb.Append(indent).AppendLine("}");

        if (!string.IsNullOrEmpty(portClass.Namespace))
        {
            sb.AppendLine("}");
        }

        spc.AddSource(portClass.HintName, Verifiable.Shared.GeneratorOutputMarker.Stamp(sb.ToString()));
    }

    private static void EmitPortMethod(
        StringBuilder sb,
        string indent,
        string declaringGlobal,
        PortMethodModel method)
    {
        var sigParams = new List<string>();

        if (!method.IsStatic)
        {
            sigParams.Add($"{declaringGlobal} __ver_instance");
        }

        foreach (var p in method.Parameters)
        {
            sigParams.Add($"{p.Type.RawTypeName} __ver_raw_{p.Name}");
        }

        sb.Append(indent).Append("public static global::Verifiable.Contracts.MarshalResult<").Append(method.ReturnGlobalName)
            .Append("> ").Append(method.Name).Append('(').Append(string.Join(", ", sigParams)).AppendLine(")");
        sb.Append(indent).AppendLine("{");

        var b = indent + "    ";
        sb.Append(b).AppendLine("var __ver_violations = new global::System.Collections.Generic.List<global::Verifiable.Contracts.ContractViolation>();");
        var counter = 0;

        foreach (var p in method.Parameters)
        {
            EmitMarshalExpression(
                sb,
                b,
                $"__ver_raw_{p.Name}",
                p.Type,
                TypeRefHelper.EscapeStringLiteral(p.Name),
                p.Name,
                p.Name,
                ref counter);
        }

        sb.AppendLine();
        sb.Append(b).AppendLine("if (__ver_violations.Count > 0)");
        sb.Append(b).AppendLine("{");
        sb.Append(b).Append("    return global::Verifiable.Contracts.MarshalResult<").Append(method.ReturnGlobalName)
            .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
        sb.Append(b).AppendLine("}");

        if (method.LeadingRequires.Count > 0)
        {
            foreach (var req in method.LeadingRequires)
            {
                var reqLit = TypeRefHelper.EscapeStringLiteral(req.ExpressionText);
                var msgText = !string.IsNullOrWhiteSpace(req.Because)
                    ? $"Precondition failed: {req.Because!.Trim()} ({req.ExpressionText})."
                    : $"Precondition '{req.ExpressionText}' failed.";
                var msgLit = TypeRefHelper.EscapeStringLiteral(msgText);
                sb.Append(b).Append("if (!(").Append(req.EvaluationExpression).AppendLine("))");
                sb.Append(b).AppendLine("{");
                sb.Append(b).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(\"requires\", ")
                    .Append(reqLit).Append(", ").Append(msgLit).AppendLine("));");
                sb.Append(b).AppendLine("}");
            }

            sb.Append(b).AppendLine("if (__ver_violations.Count > 0)");
            sb.Append(b).AppendLine("{");
            sb.Append(b).Append("    return global::Verifiable.Contracts.MarshalResult<").Append(method.ReturnGlobalName)
                .AppendLine(">.Fail(global::System.Collections.Immutable.ImmutableArray.CreateRange(__ver_violations));");
            sb.Append(b).AppendLine("}");
        }

        sb.AppendLine();
        var callTarget = method.IsStatic ? declaringGlobal : "__ver_instance";
        var callArgs = string.Join(", ", method.Parameters.Select(static p => p.Name));
        sb.Append(b).Append("return global::Verifiable.Contracts.MarshalResult<").Append(method.ReturnGlobalName)
            .Append(">.Ok(").Append(callTarget).Append('.').Append(method.Name)
            .Append('(').Append(callArgs).AppendLine("));");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitMarshalExpression(
        StringBuilder sb,
        string indent,
        string rawExpr,
        TypeShapeModel targetType,
        string fieldPathExpr,
        string memberName,
        string targetVarName,
        ref int counter)
    {
        var id = counter++;
        var targetGlobal = targetType.TargetGlobalName;

        switch (targetType.Kind)
        {
            case TypeShapeKind.NullableValue:
            case TypeShapeKind.NullableReference:
                EmitOptional(sb, targetType, new Site(indent, rawExpr, fieldPathExpr, memberName, targetVarName), id, ref counter);
                return;

            case TypeShapeKind.Constrained:
            {
                var resVar = $"__ver_res_{id}";
                sb.Append(indent).Append("var ").Append(resVar).Append(" = ").Append(targetGlobal)
                    .Append(".TryMarshal(").Append(rawExpr).Append("!, ").Append(fieldPathExpr).AppendLine(");");
                sb.Append(indent).Append("if (!").Append(resVar).Append(".IsValid) __ver_violations.AddRange(")
                    .Append(resVar).AppendLine(".Violations);");
                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                    .Append(" = ").Append(resVar).AppendLine(".Value;");
                return;
            }

            case TypeShapeKind.ReadOnlyMemory:
            {
                var elemType = targetType.ElementOrKeyType!;
                if (elemType.TargetGlobalName == "char")
                {
                    var nullMsg = TypeRefHelper.EscapeStringLiteral($"Required value '{memberName}' cannot be null.");
                    sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName).AppendLine(";");
                    sb.Append(indent).Append("if (").Append(rawExpr).AppendLine(" is null)");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                        .Append(fieldPathExpr).Append(", \"!= null\", ").Append(nullMsg).AppendLine("));");
                    sb.Append(indent).Append("    ").Append(targetVarName).AppendLine(" = global::System.ReadOnlyMemory<char>.Empty;");
                    sb.Append(indent).AppendLine("}");
                    sb.Append(indent).AppendLine("else");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    ").Append(targetVarName)
                        .Append(" = global::System.MemoryExtensions.AsMemory(").Append(rawExpr).AppendLine(");");
                    sb.Append(indent).AppendLine("}");
                    return;
                }

                var listVar = $"__ver_rawMem_{id}";
                var arrVar = $"__ver_memArr_{id}";
                var idxVar = $"__ver_i_{id}";
                var elemVar = $"__ver_e_{id}";
                var elemGlobal = elemType.TargetGlobalName;
                var nullColMsg = TypeRefHelper.EscapeStringLiteral($"Required collection '{memberName}' cannot be null.");

                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName).AppendLine(";");
                sb.Append(indent).Append("var ").Append(listVar).Append(" = ").Append(rawExpr).AppendLine(";");
                sb.Append(indent).Append("if (").Append(listVar).AppendLine(" is null)");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                    .Append(fieldPathExpr).Append(", \"!= null\", ").Append(nullColMsg).AppendLine("));");
                sb.Append(indent).Append("    ").Append(targetVarName).Append(" = global::System.ReadOnlyMemory<").Append(elemGlobal).AppendLine(">.Empty;");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).AppendLine("else");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    var ").Append(arrVar).Append(" = new ").Append(elemGlobal).Append('[').Append(listVar).AppendLine(".Count];");
                sb.Append(indent).Append("    for (var ").Append(idxVar).Append(" = 0; ").Append(idxVar)
                    .Append(" < ").Append(listVar).Append(".Count; ").Append(idxVar).AppendLine("++)");
                sb.Append(indent).AppendLine("    {");
                var memPathVar = $"__ver_mp_{id}";
                sb.Append(indent).Append("        var ").Append(memPathVar).Append(" = ").Append(fieldPathExpr)
                    .Append(" + $\"[{").Append(idxVar).AppendLine("}]\";");
                EmitMarshalExpression(sb, indent + "        ", $"{listVar}[{idxVar}]", elemType, memPathVar, $"{memberName}[]", elemVar, ref counter);
                sb.Append(indent).Append("        ").Append(arrVar).Append('[').Append(idxVar).Append("] = ").Append(elemVar).AppendLine(";");
                sb.Append(indent).AppendLine("    }");
                sb.Append(indent).Append("    ").Append(targetVarName).Append(" = new global::System.ReadOnlyMemory<")
                    .Append(elemGlobal).Append(">(").Append(arrVar).AppendLine(");");
                sb.Append(indent).AppendLine("}");
                return;
            }

            case TypeShapeKind.Collection:
            {
                var kind = targetType.CollectionKind;
                var elemType = targetType.ElementOrKeyType!;
                var valType = targetType.ValueType;
                var nullColMsg = TypeRefHelper.EscapeStringLiteral($"Required collection '{memberName}' cannot be null.");

                if (valType is not null)
                {
                    var kGlobal = elemType.TargetGlobalName;
                    var vGlobal = valType.TargetGlobalName;
                    var builderVar = $"__ver_dict_{id}";
                    var kvVar = $"__ver_kv_{id}";
                    var keyVar = $"__ver_k_{id}";
                    var valVar = $"__ver_v_{id}";
                    var beforeCount = $"__ver_errBefore_{id}";

                    sb.Append(indent).Append("var ").Append(builderVar)
                        .Append(" = global::System.Collections.Immutable.").Append(kind).Append(".CreateBuilder<")
                        .Append(kGlobal).Append(", ").Append(vGlobal).AppendLine(">();");
                    sb.Append(indent).Append("if (").Append(rawExpr).AppendLine(" is null)");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                        .Append(fieldPathExpr).Append(", \"!= null\", ").Append(nullColMsg).AppendLine("));");
                    sb.Append(indent).AppendLine("}");
                    sb.Append(indent).AppendLine("else");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    foreach (var ").Append(kvVar).Append(" in ").Append(rawExpr).AppendLine(")");
                    sb.Append(indent).AppendLine("    {");
                    sb.Append(indent).Append("        var ").Append(beforeCount).AppendLine(" = __ver_violations.Count;");
                    var dictPathVar = $"__ver_dp_{id}";
                    sb.Append(indent).Append("        var ").Append(dictPathVar).Append(" = ").Append(fieldPathExpr)
                        .Append(" + $\"[{").Append(kvVar).AppendLine(".Key}]\";");
                    EmitMarshalExpression(sb, indent + "        ", $"{kvVar}.Key", elemType, dictPathVar, $"{memberName}.Key", keyVar, ref counter);
                    EmitMarshalExpression(sb, indent + "        ", $"{kvVar}.Value", valType, dictPathVar, $"{memberName}.Value", valVar, ref counter);
                    sb.Append(indent).Append("        if (__ver_violations.Count == ").Append(beforeCount).Append(") ")
                        .Append(builderVar).Append('[').Append(keyVar).Append("] = ").Append(valVar).AppendLine(";");
                    sb.Append(indent).AppendLine("    }");
                    sb.Append(indent).AppendLine("}");
                    sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                        .Append(" = ").Append(builderVar).AppendLine(".ToImmutable();");
                    return;
                }

                var eGlobal = elemType.TargetGlobalName;
                var listVar = $"__ver_rawList_{id}";
                var idxVar = $"__ver_i_{id}";
                var elemVar = $"__ver_e_{id}";

                if (kind == "ImmutableStack")
                {
                    var stackVar = $"__ver_stack_{id}";
                    sb.Append(indent).Append("var ").Append(stackVar)
                        .Append(" = global::System.Collections.Immutable.ImmutableStack<").Append(eGlobal).AppendLine(">.Empty;");
                    sb.Append(indent).Append("var ").Append(listVar).Append(" = ").Append(rawExpr).AppendLine(";");
                    sb.Append(indent).Append("if (").Append(listVar).AppendLine(" is null)");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                        .Append(fieldPathExpr).Append(", \"!= null\", ").Append(nullColMsg).AppendLine("));");
                    sb.Append(indent).AppendLine("}");
                    sb.Append(indent).AppendLine("else");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    for (var ").Append(idxVar).Append(" = ").Append(listVar).Append(".Count - 1; ")
                        .Append(idxVar).Append(" >= 0; ").Append(idxVar).AppendLine("--)");
                    sb.Append(indent).AppendLine("    {");
                    var listPathVar = $"__ver_lp_{id}";
                    sb.Append(indent).Append("        var ").Append(listPathVar).Append(" = ").Append(fieldPathExpr)
                        .Append(" + $\"[{").Append(idxVar).AppendLine("}]\";");
                    EmitMarshalExpression(sb, indent + "        ", $"{listVar}[{idxVar}]", elemType, listPathVar, $"{memberName}[]", elemVar, ref counter);
                    sb.Append(indent).Append("        ").Append(stackVar).Append(" = ").Append(stackVar).Append(".Push(").Append(elemVar).AppendLine(");");
                    sb.Append(indent).AppendLine("    }");
                    sb.Append(indent).AppendLine("}");
                    sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                        .Append(" = ").Append(stackVar).AppendLine(";");
                    return;
                }

                if (kind == "ImmutableQueue")
                {
                    var arrVar = $"__ver_qArr_{id}";
                    sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName).AppendLine(";");
                    sb.Append(indent).Append("var ").Append(listVar).Append(" = ").Append(rawExpr).AppendLine(";");
                    sb.Append(indent).Append("if (").Append(listVar).AppendLine(" is null)");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                        .Append(fieldPathExpr).Append(", \"!= null\", ").Append(nullColMsg).AppendLine("));");
                    sb.Append(indent).Append("    ").Append(targetVarName)
                        .Append(" = global::System.Collections.Immutable.ImmutableQueue<").Append(eGlobal).AppendLine(">.Empty;");
                    sb.Append(indent).AppendLine("}");
                    sb.Append(indent).AppendLine("else");
                    sb.Append(indent).AppendLine("{");
                    sb.Append(indent).Append("    var ").Append(arrVar).Append(" = new ").Append(eGlobal).Append('[').Append(listVar).AppendLine(".Count];");
                    sb.Append(indent).Append("    for (var ").Append(idxVar).Append(" = 0; ").Append(idxVar)
                        .Append(" < ").Append(listVar).Append(".Count; ").Append(idxVar).AppendLine("++)");
                    sb.Append(indent).AppendLine("    {");
                    var listPathVar = $"__ver_lp_{id}";
                    sb.Append(indent).Append("        var ").Append(listPathVar).Append(" = ").Append(fieldPathExpr)
                        .Append(" + $\"[{").Append(idxVar).AppendLine("}]\";");
                    EmitMarshalExpression(sb, indent + "        ", $"{listVar}[{idxVar}]", elemType, listPathVar, $"{memberName}[]", elemVar, ref counter);
                    sb.Append(indent).Append("        ").Append(arrVar).Append('[').Append(idxVar).Append("] = ").Append(elemVar).AppendLine(";");
                    sb.Append(indent).AppendLine("    }");
                    sb.Append(indent).Append("    ").Append(targetVarName)
                        .Append(" = global::System.Collections.Immutable.ImmutableQueue.CreateRange(").Append(arrVar).AppendLine(");");
                    sb.Append(indent).AppendLine("}");
                    return;
                }

                var builderKind = kind is "IImmutableList" or "IReadOnlyList" ? "ImmutableList" : kind;
                var colBuilderVar = $"__ver_col_{id}";
                sb.Append(indent).Append("var ").Append(colBuilderVar)
                    .Append(" = global::System.Collections.Immutable.").Append(builderKind).Append(".CreateBuilder<")
                    .Append(eGlobal).AppendLine(">();");
                sb.Append(indent).Append("var ").Append(listVar).Append(" = ").Append(rawExpr).AppendLine(";");
                sb.Append(indent).Append("if (").Append(listVar).AppendLine(" is null)");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                    .Append(fieldPathExpr).Append(", \"!= null\", ").Append(nullColMsg).AppendLine("));");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).AppendLine("else");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    for (var ").Append(idxVar).Append(" = 0; ").Append(idxVar)
                    .Append(" < ").Append(listVar).Append(".Count; ").Append(idxVar).AppendLine("++)");
                sb.Append(indent).AppendLine("    {");
                var lpVar = $"__ver_lp_{id}";
                sb.Append(indent).Append("        var ").Append(lpVar).Append(" = ").Append(fieldPathExpr)
                    .Append(" + $\"[{").Append(idxVar).AppendLine("}]\";");
                EmitMarshalExpression(sb, indent + "        ", $"{listVar}[{idxVar}]", elemType, lpVar, $"{memberName}[]", elemVar, ref counter);
                sb.Append(indent).Append("        ").Append(colBuilderVar).Append(".Add(").Append(elemVar).AppendLine(");");
                sb.Append(indent).AppendLine("    }");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                    .Append(" = ").Append(colBuilderVar).AppendLine(".ToImmutable();");
                return;
            }

            case TypeShapeKind.Enum:
                sb.Append(indent).Append("if (!global::System.Enum.IsDefined(typeof(").Append(targetGlobal).Append("), ").Append(rawExpr).AppendLine("))");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                    .Append(fieldPathExpr).Append(", \"Enum.IsDefined\", $\"Invalid ").Append(targetType.ShortName)
                    .Append(" value '{").Append(rawExpr).AppendLine("}'.\"));");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName).Append(" = ").Append(rawExpr).AppendLine(";");
                return;

            case TypeShapeKind.String:
                sb.Append(indent).Append("if (").Append(rawExpr).AppendLine(" is null)");
                sb.Append(indent).AppendLine("{");
                sb.Append(indent).Append("    __ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
                    .Append(fieldPathExpr).AppendLine(", \"!= null\", \"String field cannot be null.\"));");
                sb.Append(indent).AppendLine("}");
                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                    .Append(" = ").Append(rawExpr).AppendLine(" ?? string.Empty;");
                return;

            case TypeShapeKind.ScalarOrKnownBcl:
                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                    .Append(" = ").Append(rawExpr).AppendLine(";");
                return;

            case TypeShapeKind.Result:
                EmitResult(sb, targetType, new Site(indent, rawExpr, fieldPathExpr, memberName, targetVarName), ref counter);
                return;

            case TypeShapeKind.Composite:
            case TypeShapeKind.ClosedUnion:
            {
                var resVar = $"__ver_res_{id}";
                sb.Append(indent).Append("var ").Append(resVar).Append(" = ").Append(targetType.GateGlobalName)
                    .Append(".TryMarshal(").Append(rawExpr).Append(", ").Append(fieldPathExpr).AppendLine(");");
                sb.Append(indent).Append("if (!").Append(resVar).Append(".IsValid) __ver_violations.AddRange(")
                    .Append(resVar).AppendLine(".Violations);");
                sb.Append(indent).Append(targetGlobal).Append(' ').Append(targetVarName)
                    .Append(" = ").Append(resVar).AppendLine(".Value;");
                return;
            }
        }
    }

    private static void EmitOptional(StringBuilder sb, TypeShapeModel type, Site site, int id, ref int counter)
    {
        var inner = type.InnerType!;
        if (type.Kind == TypeShapeKind.NullableReference && inner.Kind == TypeShapeKind.String)
        {
            sb.Append(site.Indent).Append(type.TargetGlobalName).Append(' ').Append(site.Target)
                .Append(" = ").Append(site.Raw).AppendLine(";");
            return;
        }

        var innerVar = $"__ver_opt_{id}";
        sb.Append(site.Indent).Append(type.TargetGlobalName).Append(' ').Append(site.Target).AppendLine(" = null;");
        sb.Append(site.Indent).Append("if (").Append(site.Raw).AppendLine(" is not null)");
        sb.Append(site.Indent).AppendLine("{");
        var raw = type.Kind == TypeShapeKind.NullableValue && inner.IsNullableValueInRaw ? $"{site.Raw}.Value" : site.Raw;
        EmitMarshalExpression(sb, site.Indent + "    ", raw, inner, site.Path, site.Member, innerVar, ref counter);
        sb.Append(site.Indent).Append("    ").Append(site.Target).Append(" = ").Append(innerVar).AppendLine(";");
        sb.Append(site.Indent).AppendLine("}");
    }

    /// <summary>
    /// The raw form says which side it is, and holds that side only. A missing side, both sides, or no flag is a
    /// violation: no <c>Result</c> is built from a guess, and none is ever a <see langword="default"/> one.
    /// </summary>
    private static void EmitResult(StringBuilder sb, TypeShapeModel result, Site site, ref int counter)
    {
        var inner = site.Indent + "    ";
        var member = site.Member;
        // A local, so that the compiler's null analysis follows what is tested below.
        var local = $"__ver_result_{counter++}";
        sb.Append(site.Indent).Append("var ").Append(local).Append(" = ").Append(site.Raw).AppendLine(";");
        sb.Append(site.Indent).Append(result.TargetGlobalName).Append(' ').Append(site.Target).AppendLine(" = default;");
        sb.Append(site.Indent).Append("if (").Append(local).AppendLine(" is null)");
        sb.Append(site.Indent).AppendLine("{");
        EmitViolation(sb, inner, site.Path, "!= null", $"Required result '{member}' cannot be null.");
        sb.Append(site.Indent).AppendLine("}");
        sb.Append(site.Indent).Append("else if (").Append(local).AppendLine(".IsSuccess is null)");
        sb.Append(site.Indent).AppendLine("{");
        EmitViolation(sb, inner, site.Path + " + \".IsSuccess\"", "!= null", $"Say which side the result '{member}' is: IsSuccess true with a Value, or false with an Error.");
        sb.Append(site.Indent).AppendLine("}");
        sb.Append(site.Indent).Append("else if (").Append(local).AppendLine(".IsSuccess.Value)");
        sb.Append(site.Indent).AppendLine("{");
        var within = site with { Indent = inner, Raw = local };
        var success = new Side("Value", "Error", result.ElementOrKeyType!, "Ok", "successful", "false");
        EmitSide(sb, result.TargetGlobalName, success, within, ref counter);
        sb.Append(site.Indent).AppendLine("}");
        sb.Append(site.Indent).AppendLine("else");
        sb.Append(site.Indent).AppendLine("{");
        var failure = new Side("Error", "Value", result.ValueType!, "Fail", "failed", "true");
        EmitSide(sb, result.TargetGlobalName, failure, within, ref counter);
        sb.Append(site.Indent).AppendLine("}");
    }

    private static void EmitSide(StringBuilder sb, string resultType, Side side, Site site, ref int counter)
    {
        sb.Append(site.Indent).Append("if (").Append(site.Raw).Append('.').Append(side.Other).AppendLine(" is not null)");
        sb.Append(site.Indent).AppendLine("{");
        EmitViolation(sb, site.Indent + "    ", $"{site.Path} + \".{side.Other}\"", "== null",
            $"A {side.Adjective} result has no {side.Other}. Leave {side.Other} out, or set IsSuccess to {side.OtherFlag}.");
        sb.Append(site.Indent).AppendLine("}");

        var required = side.Payload.Kind is not (TypeShapeKind.NullableValue or TypeShapeKind.NullableReference);
        var indent = required ? site.Indent + "    " : site.Indent;
        var path = $"{site.Path} + \".{side.Name}\"";
        if (required)
        {
            sb.Append(site.Indent).Append("if (").Append(site.Raw).Append('.').Append(side.Name).AppendLine(" is null)");
            sb.Append(site.Indent).AppendLine("{");
            EmitViolation(sb, indent, path, "!= null", $"A {side.Adjective} result needs its {side.Name}.");
            sb.Append(site.Indent).AppendLine("}");
            sb.Append(site.Indent).AppendLine("else");
            sb.Append(site.Indent).AppendLine("{");
        }

        var payloadVar = $"__ver_side_{counter++}";
        var raw = $"{site.Raw}.{side.Name}{(side.Payload.IsNullableValueInRaw ? ".Value" : string.Empty)}";
        EmitMarshalExpression(sb, indent, raw, side.Payload, path, $"{site.Member}.{side.Name}", payloadVar, ref counter);
        sb.Append(indent).Append(site.Target).Append(" = ").Append(resultType).Append('.').Append(side.Factory)
            .Append('(').Append(payloadVar).AppendLine(");");
        if (required)
        {
            sb.Append(site.Indent).AppendLine("}");
        }
    }

    private static void EmitViolation(StringBuilder sb, string indent, string path, string predicate, string message) =>
        sb.Append(indent).Append("__ver_violations.Add(new global::Verifiable.Contracts.ContractViolation(")
            .Append(path).Append(", ").Append(TypeRefHelper.EscapeStringLiteral(predicate)).Append(", ")
            .Append(TypeRefHelper.EscapeStringLiteral(message)).AppendLine("));");

    private static string GetQualifiedShortName(INamedTypeSymbol symbol)
    {
        var parts = new Stack<string>();
        for (var cur = symbol; cur is not null; cur = cur.ContainingType)
        {
            // Each instantiation of a generic type has a gate of its own, so its name says the type arguments.
            parts.Push(cur.Name + string.Concat(cur.TypeArguments.Select(static a => "_" + NameOfArgument(a))));
        }
        return string.Join("_", parts);
    }

    private static string NameOfArgument(ITypeSymbol type)
    {
        var name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier))
            .Replace("global::", string.Empty)
            .Replace("?", "Nullable");
        return new string(name.Select(static c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
    }

    private static string GetRawTypeShortName(INamedTypeSymbol symbol) =>
        "Raw" + GetQualifiedShortName(symbol);

    private static string GetGateShortName(INamedTypeSymbol symbol) =>
        GetQualifiedShortName(symbol) + "Gate";

    private static string GetRawGlobalName(INamedTypeSymbol symbol)
    {
        var ns = TypeRefHelper.GetNamespace(symbol);
        var name = GetRawTypeShortName(symbol);
        return string.IsNullOrEmpty(ns) ? $"global::{name}" : $"global::{ns}.{name}";
    }

    private static string GetGateGlobalName(INamedTypeSymbol symbol)
    {
        var ns = TypeRefHelper.GetNamespace(symbol);
        var name = GetGateShortName(symbol);
        return string.IsNullOrEmpty(ns) ? $"global::{name}" : $"global::{ns}.{name}";
    }

    private static string ToPascalCase(string name) =>
        string.IsNullOrEmpty(name) || char.IsUpper(name[0])
            ? name
            : char.ToUpperInvariant(name[0]) + name.Substring(1);
}
