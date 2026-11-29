using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>What the prover does with a value of a C# type.</summary>
internal enum StructuralOperation
{
    /// <summary><c>new T(...)</c>, with or without an object initializer.</summary>
    Construct,

    /// <summary><c>Equals</c>, and <c>==</c> on a record, a tuple or a field of one.</summary>
    Equate,

    /// <summary><c>x with { ... }</c>.</summary>
    Copy,

    /// <summary><c>var (a, b) = x;</c></summary>
    Deconstruct,

    /// <summary><c>x is { P: pattern }</c></summary>
    PropertyMatch,

    /// <summary><c>x is T</c>, <c>x is T t</c></summary>
    TypeTest,
}

/// <summary>
/// The answer for one operation: modelled, or refused with the text the user sees. <see cref="Conditional"/> marks a
/// refusal that a later step may still lift (a constructor body the prover follows when it is plain assignments).
/// </summary>
internal readonly record struct OperationVerdict(string? Reason, bool Conditional = false)
{
    public bool IsModelled => Reason is null;

    public static OperationVerdict Modelled => default;

    public static OperationVerdict Refused(string reason, bool conditional = false) => new(reason, conditional);

    public static OperationVerdict Of(string? reason) => new(reason);
}

/// <summary>
/// What the prover does with <see cref="Type"/> for each <see cref="StructuralOperation"/>. Each answer is worked out
/// when first asked, and kept.
/// </summary>
internal sealed class StructuralVerdict
{
    private readonly StructuralModel _model;
    private OperationVerdict? _construct, _equate, _equateViaOperator, _copy, _deconstruct, _propertyMatch, _positionalMatch, _typeTest;
    private string? _copyRules;
    private bool _copyRulesKnown;

    internal StructuralVerdict(StructuralModel model, INamedTypeSymbol type)
    {
        _model = model;
        Type = type;
    }

    public INamedTypeSymbol Type { get; }

    /// <summary>Equality through <c>Equals</c> (a field of a record, <c>a.Equals(b)</c>, <c>a == b</c> on a record).</summary>
    public OperationVerdict Equate => _equate ??= OperationVerdict.Of(_model.ComputeEqualityReason(Type, viaOperator: false, null));

    /// <summary>Equality written with <c>==</c> as a tuple element, where a user-declared operator is also run.</summary>
    public OperationVerdict EquateViaOperator => _equateViaOperator ??= OperationVerdict.Of(_model.ComputeEqualityReason(Type, viaOperator: true, null));

    /// <summary>Construction, judged by the type's constructors (a particular <c>new</c> is judged by <see cref="StructuralModel.ProjectionReason"/>).</summary>
    public OperationVerdict Construct => _construct ??= _model.ComputeConstruct(Type);

    /// <summary>The rules for <c>with</c> that need the type only: sealed, foreign, own copy constructor.</summary>
    public string? CopyRules
    {
        get
        {
            if (!_copyRulesKnown)
            {
                _copyRules = _model.ComputeCopyRules(Type);
                _copyRulesKnown = true;
            }
            return _copyRules;
        }
    }

    /// <summary><c>with</c>: <see cref="CopyRules"/>, and the type must be a modelled composite.</summary>
    public OperationVerdict Copy => _copy ??= OperationVerdict.Of(CopyRules ?? _model.CopyCompositeReason(Type));

    /// <summary>Deconstruction: a tuple's items, or a record's own compiler-written <c>Deconstruct</c>.</summary>
    public OperationVerdict Deconstruct => _deconstruct ??= _model.ComputeDeconstruct(Type);

    /// <summary>A property subpattern: read from a stored field of a modelled composite.</summary>
    public OperationVerdict PropertyMatch => _propertyMatch ??= _model.ComputePropertyMatch(Type);

    /// <summary>A positional pattern <c>x is (a, b)</c>: modelled only on tuples today (step B2 moves it onto <see cref="Deconstruct"/>).</summary>
    public OperationVerdict PositionalMatch => _positionalMatch ??= _model.ComputePositionalMatch(Type);

    /// <summary><c>x is T</c> where the subject has the static type <see cref="Type"/> itself.</summary>
    public OperationVerdict TypeTest => _typeTest ??= _model.ComputeTypeTest(Type);

    public OperationVerdict this[StructuralOperation operation] => operation switch
    {
        StructuralOperation.Construct => Construct,
        StructuralOperation.Equate => Equate,
        StructuralOperation.Copy => Copy,
        StructuralOperation.Deconstruct => Deconstruct,
        StructuralOperation.PropertyMatch => PropertyMatch,
        StructuralOperation.TypeTest => TypeTest,
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };
}

/// <summary>
/// The one place that decides whether a C# type can be treated as a structural value, for each thing the lowerer does with
/// one (<see cref="StructuralOperation"/>). Structural SMT equality, field-wise construction and copy are right only for
/// types whose C# behaviour is also structural: positional records, tuples, primitives. Where C# runs user code (a declared
/// <c>Equals</c>, a constructor body, a copy constructor, an <c>init</c> body) or compares something the model does not hold
/// (references, the runtime type of an unsealed record, private state of another assembly), the prover refuses.
/// </summary>
/// <remarks>
/// One instance belongs to one lowerer, as does the type system it reads. Equality, construction and <c>with</c> are
/// answered here; patterns and deconstruction still decide in the lowerer, and their verdicts here report what it
/// decides today so that step B2 can move them over.
/// </remarks>
internal sealed class StructuralModel
{
    private readonly Compilation _compilation;
    private readonly SmtTypeSystem _types;
    private readonly Dictionary<INamedTypeSymbol, StructuralVerdict> _verdicts = new(SymbolEqualityComparer.Default);

    public StructuralModel(Compilation compilation, SmtTypeSystem types)
    {
        _compilation = compilation;
        _types = types;
    }

    internal SmtTypeSystem Types => _types;

    /// <summary>The verdict for <paramref name="type"/> (a generic type is classified as constructed).</summary>
    public StructuralVerdict Classify(INamedTypeSymbol type)
    {
        if (!_verdicts.TryGetValue(type, out var verdict))
        {
            verdict = new StructuralVerdict(this, type);
            _verdicts[type] = verdict;
        }
        return verdict;
    }

    // ----- Equality -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Why C# equality on <paramref name="type"/> is not what structural SMT equality says, or null when it is.
    /// <paramref name="viaOperator"/> is true when the comparison is written with <c>==</c> (a tuple element), false
    /// when it goes through <c>Equals</c> (a field of a record).
    /// </summary>
    public string? EqualityReason(ITypeSymbol type, bool viaOperator)
    {
        type = UnwrapNullable(type);
        if (EqualityNeedsNoRules(type) || type is not INamedTypeSymbol named)
        {
            return null;
        }
        var verdict = Classify(named);
        return (viaOperator ? verdict.EquateViaOperator : verdict.Equate).Reason;
    }

    private static bool EqualityNeedsNoRules(ITypeSymbol type) =>
        type.SpecialType != SpecialType.None ||
        type.TypeKind is TypeKind.Enum or TypeKind.TypeParameter or TypeKind.Array or TypeKind.Dynamic or TypeKind.Pointer or
            TypeKind.FunctionPointer or TypeKind.Error ||
        CalendarArithmetic.Classify(type) != CalendarTypeKind.None;

    internal string? ComputeEqualityReason(ITypeSymbol type, bool viaOperator, HashSet<ITypeSymbol>? seen)
    {
        type = UnwrapNullable(type);
        if (EqualityNeedsNoRules(type) || type is not INamedTypeSymbol named)
        {
            return null;
        }

        var original = named.OriginalDefinition.ToDisplayString();
        if (original == "System.Collections.Immutable.ImmutableArray<T>")
        {
            return "ImmutableArray equality compares the underlying array references, not the elements; compare with SequenceEqual or lengths";
        }
        if (original is "System.Collections.Immutable.ImmutableList<T>" or
            "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or "System.Collections.Immutable.ImmutableHashSet<T>")
        {
            // These compare by reference. Their model carries the object's identity (#131): every collection an operation
            // builds gets a fresh one, so equality holds for the same object (a "board unchanged" postcondition that
            // returns the board it was given) and is not known for two collections built apart with the same items.
            return null;
        }
        if (original.StartsWith("System.Collections.Immutable.", StringComparison.Ordinal))
        {
            return $"'{named.Name}' is compared by reference, and the model does not hold its identity";
        }

        seen ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!seen.Add(named))
        {
            return null;
        }

        if (named.IsTupleType)
        {
            foreach (var element in named.TupleElements)
            {
                if (ComputeEqualityReason(element.Type, viaOperator, seen) is { } elementReason)
                {
                    return elementReason;
                }
            }
            return null;
        }

        if (IsFrameworkType(named) || VerifiableSymbolHelpers.IsConstrainedStruct(named))
        {
            return null;
        }

        if (ForeignEqualityReason(named) is { } foreignReason)
        {
            return foreignReason;
        }

        if (viaOperator && named.GetMembers().OfType<IMethodSymbol>().Any(IsUserDeclaredOperator))
        {
            return $"'{named.Name}' declares its own operator ==, which is not modeled here";
        }

        if (FindUserEquals(named) is not null)
        {
            return $"'{named.Name}' declares its own Equals, which is not modeled here; compare the fields instead";
        }

        if (!named.IsRecord && !named.IsValueType)
        {
            return $"'{named.Name}' is compared by reference; compare individual fields instead";
        }

        if (!named.IsRecord && named.IsValueType && _types.ContainsFloatingPoint(named))
        {
            // ValueType.Equals may compare the bits of a struct, and has done so for floating-point fields on some
            // runtimes, where -0.0 and 0.0 differ and two NaNs may too.
            return $"'{named.Name}' is a struct holding a double or float, and the struct's default Equals is not known to compare them as double.Equals does; " +
                   "make it a record struct, or compare the fields";
        }

        if (named.IsRecord && named.TypeKind == TypeKind.Class &&
            named.GetMembers("EqualityContract").OfType<IPropertySymbol>().Any(p => !p.IsImplicitlyDeclared && p.DeclaringSyntaxReferences.Length > 0))
        {
            return $"'{named.Name}' declares its own EqualityContract, which is not modeled here";
        }

        if (UnsealedRecordEqualityReason(named) is { } unsealedReason)
        {
            return unsealedReason;
        }

        if (_types.TryGetComposite(named, out var comp) && comp is not null)
        {
            foreach (var field in comp.Fields)
            {
                if (ComputeEqualityReason(field.Type, viaOperator: false, seen) is { } fieldReason)
                {
                    return $"field '{field.Name}': {fieldReason}";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Why the equality of a record or struct of another assembly is not structural equality over the fields seen
    /// here, or null when it is (#114). Its <c>Equals</c> is IL this compilation cannot read: the compiler's one also
    /// compares private fields, and a hand-written one may do anything. Only a <c>[Verifiable]</c> library that
    /// exported an equality marker naming exactly these fields is compared field by field.
    /// </summary>
    private string? ForeignEqualityReason(INamedTypeSymbol named)
    {
        // A record's Equals calls its base record's, so a base from another assembly compares state unseen here too.
        for (var b = named.BaseType; b is { IsRecord: true }; b = b.BaseType)
        {
            if (CrossAssemblyContractCache.IsForeign(_compilation, b))
            {
                return $"its base record '{b.Name}' is declared in another assembly, and its Equals is not known to compare only the fields visible here; compare the fields instead";
            }
        }

        if (!CrossAssemblyContractCache.IsForeign(_compilation, named) ||
            !(named.IsRecord || named.IsValueType) ||
            named.ContainingNamespace?.ToDisplayString() == "Verifiable.Contracts")
        {
            return null;
        }

        var marked = CrossAssemblyContractCache.GetEqualityFields(_compilation, named);
        if (marked is not null && _types.TryGetComposite(named, out var comp) && comp is not null &&
            comp.Fields.Count == marked.Count && comp.Fields.All(f => marked.Contains(f.Name)))
        {
            return null;
        }

        return $"'{named.Name}' is declared in another assembly, and its Equals is not known to compare exactly the fields visible here " +
               "(the compiler's also compares private fields, and one written by hand may do anything); compare the fields instead, " +
               "or make the type a sealed record in a [Verifiable] library";
    }

    /// <summary>
    /// Why equality on a record class that is not sealed is not structural equality over its modeled fields (#119), or
    /// null for a sealed record. The compiler's <c>Equals</c> also compares <c>EqualityContract</c> (the runtime type)
    /// and, through the virtual call, the fields a derived record adds; a value of the static type may be any derived
    /// record, here or in another assembly, and the model holds neither.
    /// </summary>
    internal static string? UnsealedRecordEqualityReason(INamedTypeSymbol named) =>
        named is { IsRecord: true, TypeKind: TypeKind.Class, IsSealed: false }
            ? $"'{named.Name}' is a record class that is not sealed, so the value may be a derived record, and the compiler's Equals " +
              "also compares the runtime type and the derived record's fields, which the model does not hold; seal the record, or compare the fields"
            : null;

    // ----- Construction ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Why an object creation cannot be modeled as a field projection, or null when it can: a constructor body, a
    /// property initializer or an object initializer is user code that the projection would silently skip.
    /// </summary>
    public string? ProjectionReason(IObjectCreationOperation obj) =>
        InitializerProjection.IsSupportedProjection(obj, _types, _compilation, out var reason) ? null : reason;

    /// <summary>
    /// Why an object creation cannot be modeled as a field projection and the constructor is user code the prover may
    /// still follow (see <c>LowerSourceConstructor</c>), or null when it needs no such step.
    /// </summary>
    public string? ConstructionReason(IObjectCreationOperation objCreate)
    {
        var targetType = objCreate.Type!;
        if (targetType.DeclaringSyntaxReferences.Length == 0 || VerifiableSymbolHelpers.IsConstrainedStruct(targetType))
        {
            return null;
        }
        return ProjectionReason(objCreate);
    }

    /// <summary>True when a creation of <paramref name="obj"/>'s type is a plain field projection (no user code to follow).</summary>
    public bool IsProjection(IObjectCreationOperation obj) => ProjectionReason(obj) is null;

    /// <summary>
    /// Why assigning <paramref name="member"/> (an object initializer's or <c>with</c>'s target) is not a plain store into a
    /// field of <paramref name="comp"/>, or null when it is. A hand-written <c>set</c>/<c>init</c>/<c>get</c> body may store
    /// elsewhere or change the value (<c>init =&gt; field = Math.Max(0, value)</c>).
    /// </summary>
    public static string? HandWrittenAccessorReason(ISymbol member, SmtCompositeInfo comp, ITypeSymbol owner) =>
        InitializerProjection.IsPureStoredAssignableMember(member, comp)
            ? null
            : $"Assigning '{owner.Name}.{member.Name}' is not modelled: its accessor is hand-written, so it may not store the value as written. Make it an auto-property, or use a constructor.";

    /// <summary>Why <c>with</c> cannot assign <paramref name="member"/> of <paramref name="owner"/> because it is not a stored field.</summary>
    public static string? NotStoredFieldReason(ISymbol member, SmtCompositeInfo comp, ITypeSymbol owner) =>
        comp.Fields.Any(f => f.Name == member.Name)
            ? null
            : $"'with' assigning '{owner.Name}.{member.Name}' is not modelled: it is not a stored field, so its accessor's effect is not known. Construct the new value instead.";

    /// <summary>Why an initializer's assignment to <paramref name="member"/> is dropped by a model that holds stored fields only, or null.</summary>
    public static string? NotStoredFieldAssignmentReason(ISymbol member, SmtCompositeInfo comp, ITypeSymbol owner) =>
        comp.Fields.Any(f => f.Name == member.Name)
            ? null
            : $"Assigning '{owner.Name}.{member.Name}' is not modelled: it is not a stored field, so its accessor's effect is not known. Assign the field it stores, or use a constructor.";

    internal OperationVerdict ComputeConstruct(INamedTypeSymbol type)
    {
        if (CalendarArithmetic.Classify(type) != CalendarTypeKind.None)
        {
            return OperationVerdict.Modelled;
        }
        if (IsFrameworkType(type))
        {
            // Only the constructors VerifiableSymbolHelpers.IsModelledFrameworkConstruction lists.
            foreach (var ctor in type.InstanceConstructors)
            {
                if (!VerifiableSymbolHelpers.IsModelledFrameworkConstruction(type, ctor))
                {
                    return OperationVerdict.Refused($"'{type.Name}' has a framework constructor the prover does not model: it may throw, or build a value the prover cannot see.");
                }
            }
            return OperationVerdict.Modelled;
        }
        if (VerifiableSymbolHelpers.IsConstrainedStruct(type))
        {
            return OperationVerdict.Modelled;
        }
        if (!_types.TryGetComposite(type, out var composite) || composite is null)
        {
            return OperationVerdict.Refused($"Type '{type.Name}' is not modeled as an SMT composite.");
        }

        // A record's copy constructor (the compiler's or its own) is run by `with`, and a `new` outside the record cannot call it.
        var constructors = type.InstanceConstructors
            .Where(c => !c.IsStatic && !(type.IsRecord && c.Parameters.Length == 1 &&
                                         SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, type)))
            .ToList();
        if (constructors.Count == 0)
        {
            return OperationVerdict.Modelled;
        }
        foreach (var ctor in constructors)
        {
            if (!InitializerProjection.IsProjectionConstructor(ctor, type, composite, _compilation))
            {
                return OperationVerdict.Refused($"Constructor of '{type.Name}' has custom logic and cannot be lowered as a pure projection.", conditional: true);
            }
        }
        return OperationVerdict.Modelled;
    }

    // ----- with -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Why <c>with</c> on <paramref name="type"/> is not a field-by-field copy, or null when it is: the record is not
    /// sealed (a derived record's copy constructor may copy more or change fields), it is of another assembly whose
    /// copy constructor is not known to be the compiler's, or it (or a base record) declares its own copy constructor.
    /// </summary>
    public string? CopyReason(INamedTypeSymbol type) => Classify(type).CopyRules;

    internal string? ComputeCopyRules(INamedTypeSymbol type)
    {
        var shown = type.Name;
        if (!type.IsSealed)
        {
            return $"'with' on '{shown}' is not modelled: the record is not sealed, so the value may be a derived record whose copy constructor copies more fields or changes them. Seal the record.";
        }
        if (ForeignCopyReason(type) is { } foreignReason)
        {
            return foreignReason;
        }
        // The synthesized copy constructor calls the base record's, so a hand-written one anywhere up the chain runs too.
        for (var t = type; t is { IsRecord: true }; t = t.BaseType)
        {
            var own = t;
            if (own.Constructors.Any(c => !c.IsImplicitlyDeclared && !c.IsStatic && c.Parameters.Length == 1 &&
                                          SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, own)))
            {
                return ReferenceEquals(own, type)
                    ? $"'with' on '{shown}' is not modelled: the record declares its own copy constructor, which may change the copied fields."
                    : $"'with' on '{shown}' is not modelled: its base record '{own.Name}' declares its own copy constructor, which may change the copied fields.";
            }
        }
        return null;
    }

    /// <summary>
    /// <c>with</c> on a record class of another assembly runs its copy constructor, which metadata does not show (it
    /// is private or protected): it is modelled as a field-by-field copy only when the library exported that it is
    /// the compiler's (#114).
    /// </summary>
    public string? ForeignCopyReason(INamedTypeSymbol type) =>
        CrossAssemblyContractCache.IsForeign(_compilation, type) && !CrossAssemblyContractCache.HasFieldwiseCopy(_compilation, type)
            ? $"'with' on '{type.Name}' is not modelled: the record is declared in another assembly, which does not say that its copy constructor is the compiler's field-by-field copy. Make it a sealed record in a [Verifiable] library, or construct the new value."
            : null;

    internal string? CopyCompositeReason(INamedTypeSymbol type) =>
        _types.TryGetComposite(type, out _) ? null : $"'with' on '{type.Name}' is not modelled.";

    // ----- Patterns and deconstruction: what the lowerer decides today (step B2 moves them here) ---------------------

    internal OperationVerdict ComputeDeconstruct(INamedTypeSymbol type)
    {
        if (type.IsTupleType)
        {
            return OperationVerdict.Modelled;
        }

        var deconstructs = type.GetMembers("Deconstruct").OfType<IMethodSymbol>()
            .Where(m => !m.IsStatic && m.Parameters.Length > 0 && m.Parameters.All(p => p.RefKind == RefKind.Out)).ToList();
        if (deconstructs.Count == 0)
        {
            return OperationVerdict.Refused($"'{type.Name}' has no instance Deconstruct method here.");
        }

        foreach (var d in deconstructs)
        {
            // Only the compiler-written Deconstruct of a record, which reads the member named like each parameter.
            if (!(d.IsImplicitlyDeclared && type.IsRecord))
            {
                return OperationVerdict.Refused(
                    $"calls '{type.Name}.Deconstruct', which is not modelled: only a tuple and a record's own Deconstruct are. Read the members instead.");
            }
            if (!_types.TryGetComposite(type, out var comp) || comp is null)
            {
                return OperationVerdict.Refused($"'{type.Name}' is not modeled as an SMT composite.");
            }
            foreach (var p in d.Parameters)
            {
                if (comp.Fields.All(f => f.Name != p.Name))
                {
                    return OperationVerdict.Refused($"reads '{type.Name}.{p.Name}', which is not a stored field, so its value is not known here.");
                }
            }
        }
        return OperationVerdict.Modelled;
    }

    internal OperationVerdict ComputePropertyMatch(INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String || type.IsTupleType || _types.TryGetNullableInfo(type, out _, out _, out _))
        {
            return OperationVerdict.Modelled;
        }
        return _types.TryGetComposite(type, out var comp) && comp is not null
            ? OperationVerdict.Modelled
            : OperationVerdict.Refused($"Member of '{type.Name}' cannot be read in a property pattern: it is not modeled as an SMT composite.");
    }

    internal OperationVerdict ComputePositionalMatch(INamedTypeSymbol type) =>
        type.IsTupleType && _types.TryGetComposite(type, out _)
            ? OperationVerdict.Modelled
            : OperationVerdict.Refused("only tuple patterns are supported.");

    internal OperationVerdict ComputeTypeTest(INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String || _types.TryGetNullableInfo(type, out _, out _, out _) ||
            type.IsValueType || _types.TryGetNullTerm(type, out _) || _types.TryGetComposite(type, out _))
        {
            return OperationVerdict.Modelled;
        }
        return OperationVerdict.Refused($"Unsupported type pattern on '{type.Name}' in specification or body.");
    }

    // ----- Shared symbol helpers ------------------------------------------------------------------------------------

    /// <summary>An operator written by the user (not synthesized for a record, not part of the framework).</summary>
    internal static bool IsUserDeclaredOperator(IMethodSymbol op)
    {
        if (op.MethodKind != MethodKind.UserDefinedOperator || op.Parameters.Length != 2)
        {
            return false;
        }
        return IsUserDeclared(op) && !IsFrameworkType(op.ContainingType);
    }

    /// <summary>True when a person wrote this member: it is not compiler-synthesized, in this compilation or in metadata.</summary>
    internal static bool IsUserDeclared(IMethodSymbol method)
    {
        if (method.IsImplicitlyDeclared)
        {
            return false;
        }
        return method.DeclaringSyntaxReferences.Length > 0 ||
               !method.GetAttributes().Any(a => a.AttributeClass?.Name == "CompilerGeneratedAttribute");
    }

    internal static bool IsFrameworkType(ITypeSymbol type)
    {
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) ||
               ns == "Microsoft" || ns.StartsWith("Microsoft.", StringComparison.Ordinal);
    }

    internal static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type;

    /// <summary>The <c>Equals</c> a user wrote on <paramref name="type"/> (taking the type or <c>object</c>), if any.</summary>
    internal static IMethodSymbol? FindUserEquals(INamedTypeSymbol type) =>
        type.GetMembers("Equals").OfType<IMethodSymbol>().FirstOrDefault(m =>
            !m.IsStatic && m.Parameters.Length == 1 && IsUserDeclared(m) &&
            (SymbolEqualityComparer.Default.Equals(UnwrapNullable(m.Parameters[0].Type), type) ||
             m.Parameters[0].Type.SpecialType == SpecialType.System_Object));
}
