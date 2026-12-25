using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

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
/// refusal that the call site may still lift for the member it binds to: a constructor body the prover follows when it is
/// plain assignments, or a verified hand-written <c>Equals</c> or <c>==</c> that a direct call runs.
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

    /// <summary>
    /// Equality through <c>Equals</c>: <c>a.Equals(b)</c>, a field of a record or a struct, an element of a collection.
    /// <see cref="OperationVerdict.Conditional"/> marks a type whose own <c>Equals</c> is verified code: a call written
    /// as <c>a.Equals(b)</c> runs it (the call site checks the method it binds to), and every other route refuses.
    /// </summary>
    public OperationVerdict Equate => _equate ??= _model.ComputeEquate(Type, viaOperator: false);

    /// <summary>
    /// Equality written with <c>==</c> (<c>a == b</c>, or a tuple element). <see cref="OperationVerdict.Conditional"/>
    /// marks a verified user operator, or the verified <c>Equals</c> of a record struct (whose <c>==</c> calls it): written
    /// directly as <c>a == b</c> it is run; as a tuple element it is refused.
    /// </summary>
    public OperationVerdict EquateViaOperator => _equateViaOperator ??= _model.ComputeEquate(Type, viaOperator: true);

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

    /// <summary>A positional pattern <c>x is (a, b)</c>: a tuple's items, or a record's own compiler-written <c>Deconstruct</c> (as <see cref="Deconstruct"/>).</summary>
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
/// One instance belongs to one lowerer, as does the type system it reads. Every operation in <see cref="StructuralOperation"/>
/// is answered here, and the lowerer asks before it acts.
/// <para>
/// The split between this class and the call site: a verdict here is about the type alone (is it a record, is it sealed,
/// does it declare its own <c>Equals</c> or constructor, is it a modelled composite). Anything that depends on the particular
/// expression stays at the call site, because a verdict cannot see it: the hand-written <c>init</c> body of the member a
/// <c>with</c> or initializer assigns, which constructor a <c>new</c> calls, which <c>Deconstruct</c> overload the compiler
/// chose for <c>var (a, b) = x</c> and how its out parameters map to members (by name, never by position), whether a type
/// pattern's operand is the subject's own type, whether a subject that may be null has a null value in the model, and
/// whether a property subpattern's member can be read, and which <c>Equals</c> or operator a comparison binds to (a
/// hand-written one is run only when the verdict is conditional and that method is verified). The call site asks the
/// verdict first, then makes its own checks, and refuses with the verdict's text.
/// </para>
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
    /// when it goes through <c>Equals</c> (a field of a record). A type whose own verified <c>Equals</c> a direct call may
    /// run is refused here too: this is the answer for every route but that call.
    /// </summary>
    public string? EqualityReason(ITypeSymbol type, bool viaOperator)
    {
        type = UnwrapNullable(type);
        if (type is ITypeParameterSymbol typeParameter)
        {
            return TypeParameterEqualityReason(typeParameter);
        }
        if (!viaOperator && RuntimeTypeEqualsReason(type) is { } runtimeReason)
        {
            return runtimeReason;
        }
        if (EqualityNeedsNoRules(type) || type is not INamedTypeSymbol named)
        {
            return null;
        }
        var verdict = Classify(named);
        return (viaOperator ? verdict.EquateViaOperator : verdict.Equate).Reason;
    }

    private static bool EqualityNeedsNoRules(ITypeSymbol type) =>
        type.SpecialType != SpecialType.None ||
        type.TypeKind is TypeKind.Enum or TypeKind.Array or TypeKind.Dynamic or TypeKind.Pointer or
            TypeKind.FunctionPointer or TypeKind.Error ||
        CalendarArithmetic.Classify(type) != CalendarTypeKind.None;

    internal OperationVerdict ComputeEquate(INamedTypeSymbol type, bool viaOperator)
    {
        var reason = ComputeEqualityReason(type, viaOperator, null, out var runsVerifiedUserCode);
        return reason is null ? OperationVerdict.Modelled : OperationVerdict.Refused(reason, conditional: runsVerifiedUserCode);
    }

    /// <summary>
    /// The refusal for equality on a value of a type parameter (#203): C# compares it with the <c>Equals</c> of whatever
    /// type argument it has (by reference, by a hand-written <c>Equals</c> that may not even be reflexive), which generic
    /// code cannot know, so a field, a tuple element or an item of a type parameter is never compared by the model.
    /// </summary>
    internal static string TypeParameterEqualityReason(ITypeParameterSymbol typeParameter) =>
        $"'{typeParameter.Name}' is a type parameter, so its values are compared by the Equals of the type argument, which is not known here; " +
        "compare in non-generic code, or compare the fields of a concrete type";

    /// <summary>
    /// Why a value of <paramref name="type"/>, compared with <c>Equals</c> (or hashed with <c>GetHashCode</c>), may run
    /// code that was never checked, or null when it cannot (#250). The call is virtual: it runs the members of the value's
    /// runtime type, and for <see langword="object"/>, <c>ValueType</c>, <c>Enum</c>, <see langword="dynamic"/>, an interface or a class that
    /// is not sealed that may be any type of any assembly, whatever the static type says. A sealed class whose base class
    /// (not <see langword="object"/>, and not .NET's) declares its own <c>Equals</c> runs that one. A record class that is not
    /// sealed is refused by <see cref="UnsealedRecordEqualityReason"/>.
    /// </summary>
    internal static string? RuntimeTypeEqualsReason(ITypeSymbol type)
    {
        type = UnwrapNullable(type);
        if (type.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum ||
            type.TypeKind is TypeKind.Interface or TypeKind.Dynamic ||
            type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsSealed: false, IsRecord: false, IsStatic: false })
        {
            return $"a value of '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is compared by the Equals of its runtime type, " +
                   "which may be any type of any assembly, so its code is not known to be checked; compare values of a sealed record or struct type, or compare their fields";
        }

        // A record's base records are refused by the record rules, with their own reason.
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsRecord: false } sealedClass)
        {
            for (var b = sealedClass.BaseType; b is not null && b.SpecialType != SpecialType.System_Object; b = b.BaseType)
            {
                if (!IsFrameworkType(b) && b.GetMembers("Equals").OfType<IMethodSymbol>().Any(m => m is { IsStatic: false, Parameters.Length: 1 } && IsUserDeclared(m)))
                {
                    return $"'{type.Name}' is compared by the Equals its base class '{b.Name}' declares; compare the fields instead";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// For a generic struct of .NET (<c>KeyValuePair&lt;TKey, TValue&gt;</c>): why its equality is not the model's, or
    /// null. Its default <c>ValueType.Equals</c> compares each field with that field's <c>Equals</c>, and may compare the
    /// bits of a floating-point one; a struct of .NET that is not generic holds only .NET's own types.
    /// </summary>
    private string? FrameworkStructArgumentsReason(INamedTypeSymbol named, HashSet<ITypeSymbol> seen)
    {
        if (!named.IsValueType || !named.IsGenericType || named.IsTupleType)
        {
            return null;
        }

        foreach (var argument in CfgSsaLowerer.AllTypeArguments(named))
        {
            if (ComputeEqualityReason(argument, viaOperator: false, seen) is { } argumentReason)
            {
                return $"'{named.Name}' compares its '{argument.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' values with their Equals: {argumentReason}";
            }
            if (_types.ContainsFloatingPoint(argument))
            {
                return $"'{named.Name}' holds a double or float (or a Half), and the struct's default Equals is not known to compare them as double.Equals does; compare its parts";
            }
        }

        return null;
    }

    /// <summary>The refusal for a type whose values C# compares by reference, which the model does not hold.</summary>
    internal static string ByReferenceReason(ITypeSymbol type) =>
        $"'{type.Name}' is compared by reference; compare individual fields instead";

    /// <summary>Why a tuple's elements are not compared as the model compares them (the first element's reason), or null.</summary>
    private string? TupleEqualityReason(INamedTypeSymbol tuple, bool viaOperator, HashSet<ITypeSymbol> seen)
    {
        foreach (var element in tuple.TupleElements)
        {
            if (ComputeEqualityReason(element.Type, viaOperator, seen) is { } elementReason)
            {
                return elementReason;
            }
        }
        return null;
    }

    private string? ComputeEqualityReason(ITypeSymbol type, bool viaOperator, HashSet<ITypeSymbol>? seen) =>
        ComputeEqualityReason(type, viaOperator, seen, out _);

    private string? ComputeEqualityReason(ITypeSymbol type, bool viaOperator, HashSet<ITypeSymbol>? seen, out bool runsVerifiedUserCode)
    {
        runsVerifiedUserCode = false;
        type = UnwrapNullable(type);
        if (type is ITypeParameterSymbol typeParameter)
        {
            return TypeParameterEqualityReason(typeParameter);
        }
        if (!viaOperator && RuntimeTypeEqualsReason(type) is { } runtimeReason)
        {
            // A field of a record or struct, an element of a tuple compared with Equals, a key: compared by the Equals
            // of the value's runtime type (#250).
            return runtimeReason;
        }
        if (EqualityNeedsNoRules(type) || type is not INamedTypeSymbol named)
        {
            return null;
        }

        var original = Verifiable.Shared.CheckedCodeRules.FrameworkName(named);
        if (original is "System.ReadOnlySpan<T>" or "System.ReadOnlyMemory<T>")
        {
            // Equality on a span compares where it starts in memory and how long it is, and on a memory the object, offset and length:
            // the model holds neither (#203). Compare the lengths and the items.
            return $"'{named.Name}' compares where the items are held, not the items; compare the lengths and the items";
        }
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
            return TupleEqualityReason(named, viaOperator, seen);
        }

        // A [TypeAlias<T>] / [Refined<T>] struct is compared as its underlying value when the compiler's Equals of the
        // record struct the generator completes does exactly that. One that declares its own Equals, GetHashCode or
        // IEquatable implementation runs it. The attribute only adds this requirement (#318): every check below applies
        // too, so a hand-written operator ==, a stored field the model does not hold, a type of another assembly whose
        // Equals is not recorded as comparing exactly Value, and unchecked static initialization are refused as for any
        // struct.
        if (VerifiableSymbolHelpers.IsConstrainedStruct(named) && ConstrainedStructEqualityReason(named) is { } constrainedReason)
        {
            return constrainedReason;
        }

        if (IsFrameworkType(named))
        {
            // A struct of .NET that keeps the default ValueType.Equals (KeyValuePair<TKey, TValue>) compares each of its
            // fields with that field's Equals, so its type arguments are compared as fields are (#250).
            return FrameworkStructArgumentsReason(named, seen);
        }

        if (ExplicitEquatableReason(named) is { } explicitReason)
        {
            return explicitReason;
        }

        // User code first: a verified Equals or operator may still be run where it is called directly, whatever else
        // keeps the compiler's equality from being modelled.
        if (viaOperator && UserEqualityOperators(named) is { Count: > 0 } operators)
        {
            runsVerifiedUserCode = operators.All(m => VerifiableGatekeeperAnalyzer.MayCall(_compilation.Assembly, m, site: null, inSpecification: false));
            return runsVerifiedUserCode
                ? $"'{named.Name}' declares its own operator ==, which the prover runs only where it is written directly (x == y); compare the fields instead"
                : $"'{named.Name}' declares its own operator ==, which is not [Verifiable], so its body is not proved; mark the type [Verifiable], or compare the fields instead";
        }

        if (viaOperator && !named.IsRecord && !named.IsValueType)
        {
            // A class's == compares references, whatever its Equals does.
            return ByReferenceReason(named);
        }

        if (UserEqualsMethods(named) is { Count: > 0 } userEquals)
        {
            var verified = userEquals.All(m => VerifiableGatekeeperAnalyzer.MayCall(_compilation.Assembly, m, site: null, inSpecification: false));
            if (!verified)
            {
                return $"'{named.Name}' declares its own Equals, which is not [Verifiable], so its body is not proved; mark the type [Verifiable], or compare the fields instead";
            }
            if (viaOperator && named.IsRecord && !named.IsValueType)
            {
                // The record class's == is `(object)l == r || (l?.Equals(r) ?? false)`: it compares references first.
                return $"'{named.Name}' declares its own Equals, and == on a record class compares the references before it calls Equals, which the model does not hold; call Equals, or compare the fields instead";
            }
            runsVerifiedUserCode = true;
            return $"'{named.Name}' declares its own Equals, which the prover runs only where it is called directly (x.Equals(y){(named.IsRecord && named.IsValueType ? ", or x == y" : "")}); compare the fields instead";
        }

        if (ForeignEqualityReason(named) is { } foreignReason)
        {
            return foreignReason;
        }

        if (BaseRecordEqualityReason(named) is { } baseReason)
        {
            return baseReason;
        }

        if (!named.IsRecord && !named.IsValueType)
        {
            return ByReferenceReason(named);
        }

        if (MayCompareBitwise(named))
        {
            // ValueType.Equals may compare the bits of a struct, and has done so for floating-point fields on some
            // runtimes, where -0.0 and 0.0 differ and two NaNs may too.
            return $"'{named.Name}' is a struct holding a double or float (or a Half), and the struct's default Equals is not known to compare them as double.Equals does; " +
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

        if (UnmodelledStorageReason(named) is { } storageReason)
        {
            return storageReason;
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
    /// Whether <paramref name="named"/> is a constrained struct of another assembly whose generator recorded that its
    /// <c>Equals</c> is the compiler's for the record struct it completes, comparing exactly <c>Value</c> (#318): metadata
    /// does not mark a record struct as a record, and its <c>Equals</c> compares the value with
    /// <c>EqualityComparer&lt;T&gt;.Default</c>, not bit by bit as <c>ValueType.Equals</c> may.
    /// </summary>
    private bool IsGeneratedConstrainedRecordStruct(INamedTypeSymbol named) =>
        VerifiableSymbolHelpers.IsConstrainedStruct(named) &&
        CrossAssemblyContractCache.IsForeign(_compilation, named) &&
        IsRecordedAsComparingValue(named);

    /// <summary>Whether the <c>Equality</c> entry of <paramref name="named"/> names exactly <c>Value</c>, and its instance fields are only <c>Value</c>'s (<see cref="StoresOnlyValue"/>).</summary>
    private bool IsRecordedAsComparingValue(INamedTypeSymbol named) =>
        CrossAssemblyContractCache.GetEqualityFields(_compilation, named) is { Count: 1 } fields && fields.Contains("Value", StringComparer.Ordinal) && StoresOnlyValue(named);

    /// <summary>
    /// Whether every instance field of the constrained struct <paramref name="named"/>, as this compilation sees it (its
    /// metadata, or its library's source), is <c>Value</c>'s (#339). The model of a constrained struct holds only
    /// <c>Value</c>, so its <c>Equality</c> entry is checked against the type's own fields, as a record's is against the
    /// fields the model holds: a part its library's generator did not see may have added one, which the compiler's
    /// <c>Equals</c> compares too.
    /// </summary>
    private static bool StoresOnlyValue(INamedTypeSymbol named) =>
        named.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic && !f.IsConst)
            .All(f => f.AssociatedSymbol is IPropertySymbol { Name: "Value" } || string.Equals(f.Name, "<Value>k__BackingField", StringComparison.Ordinal));

    /// <summary>
    /// Whether <paramref name="named"/> is a struct whose <c>Equals</c> may be <c>ValueType.Equals</c> over floating-point
    /// fields: not a record (as far as this compilation can tell), nor a constrained struct of another assembly recorded
    /// as the generator's record struct.
    /// </summary>
    private bool MayCompareBitwise(INamedTypeSymbol named) =>
        !named.IsRecord && named.IsValueType && !IsGeneratedConstrainedRecordStruct(named) && _types.ContainsFloatingPoint(named);

    /// <summary>Whether <paramref name="constructor"/> of the constrained struct <paramref name="type"/> is the generator's or the compiler's (implicit, or a record's copy constructor).</summary>
    private static bool IsGeneratorOrCompilerConstructor(INamedTypeSymbol type, IMethodSymbol constructor)
    {
        if (constructor.IsImplicitlyDeclared || VerifiableSymbolHelpers.IsGeneratedConstrainedMember(constructor))
        {
            return true;
        }

        return type.IsRecord && constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type);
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
            Verifiable.Shared.CheckedCodeRules.IsContractsAssembly(_compilation, named.OriginalDefinition.ContainingAssembly))
        {
            return null;
        }

        var marked = CrossAssemblyContractCache.GetEqualityFields(_compilation, named);
        if (marked is not null && _types.TryGetComposite(named, out var comp) && comp is not null &&
            !comp.HasSharedNames && comp.Fields.Count == marked.Count && comp.Fields.All(f => marked.Contains(f.Name)) &&
            (!VerifiableSymbolHelpers.IsConstrainedStruct(named) || StoresOnlyValue(named)))
        {
            // The comparison runs the type's Equals (and == its operators). They are the compiler's (a hand-written one is
            // refused above), and what they call, each field's Equals, is vetted here for this instantiation, below, as
            // the compiler-written members of this compilation are (#250). A static operator, or a first use of a
            // default value, also runs the type's static initialization, which must be recorded as checked there.
            return CfgSsaLowerer.UncheckedStaticInitializationReason(_compilation, named);
        }

        return $"'{named.Name}' is declared in another assembly, and its Equals is not known to compare exactly the fields visible here " +
               "(the compiler's also compares private fields, and one written by hand may do anything); compare the fields instead, " +
               "or make the type a sealed record in a [Verifiable] library";
    }

    /// <summary>
    /// Why equality on a record class is not structural equality because of a record it derives from (#253), or null. The
    /// compiler's <c>Equals(D?)</c> calls <c>base.Equals((B?)other)</c> and compares only the fields <c>D</c> declares
    /// itself, so a base record anywhere up the chain that declares its own <c>Equals(B?)</c> decides what the base's part
    /// of the comparison is (it may ignore <c>B</c>'s fields, or anything else), and the model's field-by-field comparison
    /// is wrong. A base record that declares its own <c>EqualityContract</c> is refused too: the compiler's equality reads it.
    /// </summary>
    internal static string? BaseRecordEqualityReason(INamedTypeSymbol named)
    {
        if (!named.IsRecord || named.TypeKind != TypeKind.Class)
        {
            return null;
        }

        for (var b = named.BaseType; b is { IsRecord: true }; b = b.BaseType)
        {
            if (UserEqualsMethods(b).Count > 0 || ExplicitEquatableImplementations(b).Count > 0)
            {
                return $"its base record '{b.Name}' declares its own Equals, which the compiler's Equals of '{named.Name}' calls for the fields of '{b.Name}', " +
                       "and the model compares those fields instead; compare the fields instead, or make the base record use the compiler's Equals";
            }

            if (DeclaresEqualityContract(b))
            {
                return $"its base record '{b.Name}' declares its own EqualityContract, which the compiler's Equals reads and the model does not; compare the fields instead";
            }
        }

        return null;
    }

    /// <summary>True when <paramref name="record"/> declares its own <c>EqualityContract</c> (not the compiler's).</summary>
    private static bool DeclaresEqualityContract(INamedTypeSymbol record) =>
        record.GetMembers("EqualityContract").OfType<IPropertySymbol>().Any(p => !p.IsImplicitlyDeclared && p.DeclaringSyntaxReferences.Length > 0);

    /// <summary>
    /// Why the model's fields of <paramref name="named"/> are not all the state that C#'s equality compares, or null when
    /// they are (#252). The compiler's <c>Equals</c> of a record, and <c>ValueType.Equals</c>, compare every instance
    /// field the type and its bases declare, backing fields included. A field the model holds no slot for would be left
    /// out of the comparison, so two values that differ in it would be proved equal: the storage of a property whose
    /// getter is hand-written over the <c>field</c> keyword (<c>get =&gt; field; init;</c>), of a partial property's
    /// implementation, or of a <c>[Ghost]</c> member, which exists at run time.
    /// </summary>
    private string? UnmodelledStorageReason(INamedTypeSymbol named)
    {
        if (!_types.TryGetComposite(named, out var comp) || comp is null)
        {
            return null;
        }

        for (INamedTypeSymbol? cur = named;
             cur is not null && cur.SpecialType != SpecialType.System_Object && cur.SpecialType != SpecialType.System_ValueType;
             cur = cur.BaseType)
        {
            if (cur.DeclaringSyntaxReferences.IsDefaultOrEmpty)
            {
                // A type of another assembly: ForeignEqualityReason decides.
                continue;
            }

            foreach (var field in cur.GetMembers().OfType<IFieldSymbol>())
            {
                if (field.IsStatic || field.IsConst || comp.SlotOf(field) is not null)
                {
                    continue;
                }

                var shown = field.AssociatedSymbol is { } owner ? $"the storage of '{owner.Name}'" : $"the field '{field.Name}'";
                return $"'{cur.Name}' has {shown}, which equality compares but the model does not hold " +
                       "(a property whose accessors are hand-written over the 'field' keyword, a partial property, or a [Ghost] member); " +
                       "compare the fields instead, or make it an auto-property";
            }
        }

        return null;
    }

    /// <summary>
    /// Why the hash code of a key of type <paramref name="type"/> (of a hashed set or dictionary, or a <c>Distinct</c> or
    /// <c>GroupBy</c>) may not agree with the equality the model holds, or null when it does (#253, #266). A hashed
    /// collection finds a key by its hash code first: two keys the model holds equal are one key only when their hash
    /// codes are equal too. Only the compiler's <c>GetHashCode</c> and the framework's are known to agree with the
    /// equality the model holds. One written by hand is refused even when it is verified: the prover does not prove that
    /// equal keys hash alike, and a hash over the fields need not (<c>0.0</c> and <c>-0.0</c> are equal doubles with
    /// different bits, <c>1.0m</c> and <c>1.00m</c> are equal decimals that print differently, and one instant at two
    /// offsets is one <c>DateTimeOffset</c>). It is looked for on the type, its base records and every field of it, at any
    /// depth. A sorted set or dictionary never hashes, so its keys are not asked this.
    /// </summary>
    internal string? HashCodeReason(ITypeSymbol type) => HashCodeReason(type, [with(SymbolEqualityComparer.Default)]);

    private string? HashCodeReason(ITypeSymbol type, HashSet<ITypeSymbol> seen)
    {
        type = UnwrapNullable(type);
        if (RuntimeTypeEqualsReason(type) is { } runtimeReason)
        {
            // GetHashCode is virtual too: the runtime type's runs (#250).
            return runtimeReason.Replace("Equals", "Equals and GetHashCode");
        }
        if (type is not INamedTypeSymbol named || !seen.Add(named) || named.TypeKind == TypeKind.Enum)
        {
            return null;
        }
        if (IsFrameworkType(named) && !named.IsTupleType)
        {
            return FrameworkHashCodeReason(named, seen);
        }

        if (named.IsTupleType)
        {
            return named.TupleElements.Select(e => HashCodeReason(e.Type, seen)).FirstOrDefault(r => r is not null);
        }

        if (UserGetHashCodeReason(named) is { } userHashReason)
        {
            return userHashReason;
        }

        // A key of another assembly's type (a default value of it, say) may run its static initialization first (#250).
        if (CfgSsaLowerer.UncheckedStaticInitializationReason(_compilation, named) is { } staticReason)
        {
            return staticReason;
        }

        if (_types.TryGetComposite(named, out var comp) && comp is not null)
        {
            foreach (var field in comp.Fields)
            {
                if (HashCodeReason(field.Type, seen) is { } fieldReason)
                {
                    return $"field '{field.Name}': {fieldReason}";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A generic struct of .NET (KeyValuePair&lt;TKey, TValue&gt;) hashes its fields with their GetHashCode (#250): why one of its
    /// type arguments cannot be hashed, or null.
    /// </summary>
    private string? FrameworkHashCodeReason(INamedTypeSymbol named, HashSet<ITypeSymbol> seen) =>
        named.IsValueType && named.IsGenericType
            ? CfgSsaLowerer.AllTypeArguments(named).Select(a => HashCodeReason(a, seen)).FirstOrDefault(r => r is not null)
            : null;

    /// <summary>Why a <c>GetHashCode</c> a user wrote on <paramref name="named"/> or a base class is not trusted, or null.</summary>
    private static string? UserGetHashCodeReason(INamedTypeSymbol named)
    {
        // The framework's own GetHashCode (a base such as System.Enum, or a framework type) is the one its Equals agrees with.
        for (INamedTypeSymbol? cur = named;
             cur is not null && !IsFrameworkType(cur);
             cur = cur.BaseType)
        {
            if (UserGetHashCode(cur) is not null)
            {
                return $"'{cur.Name}' declares its own GetHashCode, which is not known to give equal keys equal hash codes (a hashed set or dictionary " +
                       "finds a key by its hash code first, and a hash over the fields may tell apart values that are equal, such as 0.0 and -0.0); " +
                       "remove it so the compiler writes one, or key by the fields";
            }
        }

        return null;
    }

    /// <summary>The instance <c>GetHashCode()</c> a user wrote on <paramref name="type"/> itself, if any.</summary>
    private static IMethodSymbol? UserGetHashCode(INamedTypeSymbol type) =>
        type.GetMembers("GetHashCode").OfType<IMethodSymbol>()
            .FirstOrDefault(hash => hash is { IsStatic: false, Parameters.Length: 0 } && IsUserDeclared(hash));

    /// <summary>
    /// The <c>IEquatable&lt;T&gt;.Equals</c> implementations a user wrote on <paramref name="type"/> that are not a method
    /// named <c>Equals</c> (#266): an explicit implementation (<c>bool IEquatable&lt;K&gt;.Equals(K? o)</c>), which
    /// <c>EqualityComparer&lt;K&gt;.Default</c> runs, and with it the compiler's <c>Equals</c> of every record, tuple and
    /// struct holding a <c>K</c> and every hashed set or dictionary keyed by one.
    /// </summary>
    internal static List<IMethodSymbol> ExplicitEquatableImplementations(INamedTypeSymbol type)
    {
        var found = new List<IMethodSymbol>();
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => m.ExplicitInterfaceImplementations.Any(IsEquatableEquals) && IsUserDeclared(m)))
        {
            found.Add(method);
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (!string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(iface.OriginalDefinition), "System.IEquatable<T>", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var member in iface.GetMembers("Equals").OfType<IMethodSymbol>())
            {
                if (type.FindImplementationForInterfaceMember(member) is IMethodSymbol impl && IsUnlistedEquatableImplementation(impl, type, found))
                {
                    found.Add(impl);
                }
            }
        }

        return found;
    }

    private static bool IsEquatableEquals(IMethodSymbol m) => string.Equals(m.Name, "Equals", StringComparison.Ordinal) && string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(m.ContainingType?.OriginalDefinition), "System.IEquatable<T>", StringComparison.Ordinal);

    /// <summary>
    /// Why the equality of <paramref name="named"/> runs an <c>IEquatable&lt;T&gt;.Equals</c> written by hand that is not the
    /// type's own <c>Equals</c> method (#266), or null. The model never runs it, verified or not: a direct call
    /// <c>x.Equals(y)</c> binds to another method, so it is refused on every route.
    /// </summary>
    private static string? ExplicitEquatableReason(INamedTypeSymbol named) =>
        ExplicitEquatableImplementations(named) is { Count: > 0 } impls
            ? $"'{impls[0].ContainingType.Name}' implements IEquatable<{named.Name}>.Equals by hand ('{impls[0].Name}'), which the default comparer, " +
              "and the compiler's Equals of every record, tuple and struct holding one, run instead of the comparison the model holds; " +
              "remove it, or compare the fields instead"
            : null;

    /// <summary>
    /// A user-written <c>IEquatable&lt;T&gt;.Equals</c> implementation of <paramref name="type"/> that is not yet in
    /// <paramref name="found"/> and is not a user <c>Equals</c> method on the type itself.
    /// </summary>
    private static bool IsUnlistedEquatableImplementation(IMethodSymbol impl, INamedTypeSymbol type, List<IMethodSymbol> found)
    {
        if (!IsUserDeclared(impl) || DotNetIdentity.Declares(impl.ContainingType) || IsUserEquals(impl))
        {
            return false;
        }

        return !found.Contains(impl, SymbolEqualityComparer.Default) && !IsOwnEqualsMethod(impl, type);
    }

    private static bool IsOwnEqualsMethod(IMethodSymbol method, INamedTypeSymbol type) =>
        string.Equals(method.Name, "Equals", StringComparison.Ordinal) && SymbolEqualityComparer.Default.Equals(method.ContainingType, type);

    /// <summary>A user-written instance <c>Equals(x)</c>, <c>GetHashCode()</c> or explicit <c>IEquatable&lt;T&gt;.Equals</c>.</summary>
    private static bool DeclaresOwnEquality(IMethodSymbol m) =>
        IsUserDeclared(m) && !m.IsStatic && IsEqualityMemberShape(m);

    private static bool IsEqualityMemberShape(IMethodSymbol m) =>
        IsEqualsShape(m) || IsGetHashCodeShape(m) || m.ExplicitInterfaceImplementations.Any(IsEquatableEquals);

    private static bool IsEqualsShape(IMethodSymbol m) =>
        string.Equals(m.Name, "Equals", StringComparison.Ordinal) && m.Parameters.Length == 1;

    private static bool IsGetHashCodeShape(IMethodSymbol m) =>
        string.Equals(m.Name, "GetHashCode", StringComparison.Ordinal) && m.Parameters.Length == 0;

    /// <summary>
    /// Why a <c>[TypeAlias&lt;T&gt;]</c> / <c>[Refined&lt;T&gt;]</c> struct is not compared and hashed as its underlying value,
    /// or null when it is (#266): it declares its own <c>Equals</c>, <c>GetHashCode</c> or <c>IEquatable</c>
    /// implementation, which C# runs where the model compares the values.
    /// </summary>
    internal static string? ConstrainedStructEqualityReason(INamedTypeSymbol named)
    {
        var own = named.GetMembers().OfType<IMethodSymbol>().FirstOrDefault(DeclaresOwnEquality);
        if (own is null)
        {
            return null;
        }

        var member = string.Equals(own.Name, "GetHashCode", StringComparison.Ordinal) ? "GetHashCode" : "Equals";
        return $"'{named.Name}' is a constrained struct that declares its own {member}, which C# runs where the model " +
              "compares the underlying values; remove it so the compiler writes one";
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
        // The generator's positional constructor of a constrained struct is modelled by its meaning (it stores Value after
        // checking IsValid). A constructor the project wrote in its own part is code like any other (#318): the attribute
        // alone skips nothing.
        if (targetType.DeclaringSyntaxReferences.Length == 0 ||
            objCreate.Constructor is { } ctor && VerifiableSymbolHelpers.IsGeneratedConstrainedMember(ctor))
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

    /// <summary>The refusal for a constructor body that assigns <paramref name="member"/>, whose accessor is hand-written.</summary>
    public static string HandWrittenAccessorInConstructorReason(ISymbol member, ITypeSymbol owner) =>
        $"The constructor of '{owner.Name}' assigns '{member.Name}', whose accessor is hand-written, so it may not store the value as written. Make it an auto-property, or assign the field it stores.";

    /// <summary>Why <c>with</c> cannot assign <paramref name="member"/> of <paramref name="owner"/> because it is not a stored field.</summary>
    public static string? NotStoredFieldReason(ISymbol member, SmtCompositeInfo comp, ITypeSymbol owner) =>
        InitializerProjection.AssignedSlot(comp, owner, member, out _) is not null
            ? null
            : $"'with' assigning '{owner.Name}.{member.Name}' is not modelled: it is not a stored field, so its accessor's effect is not known. Construct the new value instead.";

    /// <summary>Why an initializer's assignment to <paramref name="member"/> is dropped by a model that holds stored fields only, or null.</summary>
    public static string? NotStoredFieldAssignmentReason(ISymbol member, SmtCompositeInfo comp, ITypeSymbol owner) =>
        InitializerProjection.AssignedSlot(comp, owner, member, out _) is not null
            ? null
            : $"Assigning '{owner.Name}.{member.Name}' is not modelled: it is not a stored field, so its accessor's effect is not known. Assign the field it stores, or use a constructor.";

    internal OperationVerdict ComputeConstruct(INamedTypeSymbol type)
    {
        if (CalendarArithmetic.Classify(type) != CalendarTypeKind.None)
        {
            return OperationVerdict.Modelled;
        }
        if (DotNetIdentity.Declares(type))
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
        // A constrained struct is built by the generator's constructors, modelled by their meaning; one the project or
        // another assembly wrote is followed or refused like any other (#318).
        if (VerifiableSymbolHelpers.IsConstrainedStruct(type) && type.InstanceConstructors.All(c => IsGeneratorOrCompilerConstructor(type, c)))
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

    // ----- Patterns and deconstruction -------------------------------------------------------------------------------

    /// <summary>The refusal text for a positional pattern on something with no <c>Deconstruct</c> and no tuple (the lowerer prefixes the pattern).</summary>
    internal const string PositionalTupleOnlyReason = "only tuple patterns are supported.";

    /// <summary>
    /// Deconstruction of <paramref name="type"/>: a tuple's items, or a record's own compiler-written <c>Deconstruct</c>
    /// (found on the record or on a base record, here or in a <c>[Verifiable]</c> library that says so, see
    /// <see cref="IsCompilerDeconstruct"/>), whose out parameters are read from the member of the same name. A
    /// hand-written, extension or framework <c>Deconstruct</c> is code the model does not follow. Which overload the
    /// compiler picks for a given <c>var (a, b) = x</c> is the call site's to check.
    /// </summary>
    internal OperationVerdict ComputeDeconstruct(INamedTypeSymbol type)
    {
        if (type.IsTupleType)
        {
            return OperationVerdict.Modelled;
        }

        var deconstructs = new List<IMethodSymbol>();
        for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
        {
            deconstructs.AddRange(t.GetMembers("Deconstruct").OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && m.Parameters.Length > 0 && m.Parameters.All(p => p.RefKind == RefKind.Out)));
        }
        if (deconstructs.Count == 0)
        {
            return OperationVerdict.Refused($"'{type.Name}' has no instance Deconstruct method here.");
        }

        var compilerWritten = deconstructs.Where(IsCompilerDeconstruct).ToList();
        if (compilerWritten.Count == 0)
        {
            return OperationVerdict.Refused(NotModelledDeconstruct(deconstructs[0].ContainingType));
        }
        if (!_types.TryGetComposite(type, out var comp) || comp is null)
        {
            return OperationVerdict.Refused(NotModelledDeconstruct(compilerWritten[0].ContainingType));
        }
        foreach (var d in compilerWritten)
        {
            foreach (var p in d.Parameters)
            {
                if (DeconstructedSlot(_compilation, comp, d, p, type, out var why) is null)
                {
                    return OperationVerdict.Refused(why!);
                }
            }
        }
        return OperationVerdict.Modelled;
    }

    /// <summary>
    /// The slot the compiler-written <paramref name="deconstruct"/> reads for its out parameter <paramref name="parameter"/>
    /// on a value of <paramref name="receiverType"/>, or null with <paramref name="reason"/>. The compiler's Deconstruct
    /// reads the record's positional member of that name, which is the record's own member of the name, or the nearest
    /// inherited one, as the compiler binds a positional parameter to an existing member; it may be a computed property
    /// that hides a stored one of the same name (#251 review), which is not read from any slot. The member is found once,
    /// from the type that declares the Deconstruct, and its slot by symbol (#249), never the slot named like it. A
    /// virtual member runs the implementation of the value's exact type, so it is refused when that type is not known.
    /// </summary>
    internal static SmtFieldInfo? DeconstructedSlot(
        Compilation compilation, SmtCompositeInfo comp, IMethodSymbol deconstruct, IParameterSymbol parameter, ITypeSymbol receiverType,
        out string? reason)
    {
        reason = null;
        var name = parameter.Name;
        var record = deconstruct.ContainingType;
        ISymbol? member = null;
        for (var t = record; t is not null && member is null; t = t.BaseType)
        {
            foreach (var m in t.GetMembers(name))
            {
                if (m.IsStatic)
                {
                    continue;
                }
                // The compiler binds the positional member as a lookup in the record does: a member it cannot access there
                // is passed over, and one it can is the member, also a private one of a type the record is nested in
                // (#251 re-review: the model skipped every private inherited member). Accessibility is the compiler's own
                // rule; a member passed over for any reason but plain privacy (internal or private protected across
                // assemblies) is refused rather than reasoned about.
                if (!SymbolEqualityComparer.Default.Equals(t, record) && !compilation.IsSymbolAccessibleWithin(m, record))
                {
                    if (m.DeclaredAccessibility != Accessibility.Private)
                    {
                        reason = $"reads '{receiverType.Name}.{name}', and which member of that name it reads is not known here.";
                        return null;
                    }
                    continue;
                }
                if (m is not (IFieldSymbol or IPropertySymbol { IsIndexer: false }))
                {
                    reason = $"reads '{receiverType.Name}.{name}', which is not a stored field, so its value is not known here.";
                    return null;
                }
                member = m;
                break;
            }
        }

        if (member is IPropertySymbol property && CfgSsaLowerer.IsOverridable(property))
        {
            if (!CfgSsaLowerer.IsExactType(receiverType) || property.GetMethod is not { } getter ||
                CfgSsaLowerer.ExactImplementation(receiverType, getter) is not { AssociatedSymbol: IPropertySymbol implementation })
            {
                reason = $"reads '{receiverType.Name}.{name}', which is virtual, and which implementation runs is not known here.";
                return null;
            }
            member = implementation;
        }

        if (member is null || comp.SlotOf(member) is not { } slot)
        {
            reason = $"reads '{receiverType.Name}.{name}', which is not a stored field, so its value is not known here.";
            return null;
        }
        return slot;
    }

    /// <summary>
    /// True for a record's compiler-written <c>Deconstruct</c>: declared in this compilation by the compiler, or in a
    /// <c>[Verifiable]</c> library that exported that it is the compiler's (metadata does not say so by itself).
    /// </summary>
    internal bool IsCompilerDeconstruct(IMethodSymbol d) =>
        d is { Name: "Deconstruct", IsStatic: false, ReducedFrom: null } &&
        (d is { IsImplicitlyDeclared: true, ContainingType.IsRecord: true } || CrossAssemblyContractCache.IsExportedCompilerDeconstruct(_compilation, d));

    /// <summary>The refusal for a <c>Deconstruct</c> that is not the compiler's, in the form the lowerer's message continues from "Deconstruction 'x' ".</summary>
    internal static string NotModelledDeconstruct(INamedTypeSymbol declaring) =>
        $"calls '{declaring.Name}.Deconstruct', which is not modelled: only a tuple and a record's own Deconstruct are. Read the members instead.";

    /// <summary>
    /// A property subpattern on <paramref name="type"/>. Whether a particular member can be read (a stored field, a count, a
    /// calendar component, a computed property) is answered by the member read at the call site, which refuses with its own
    /// text; the type alone refuses nothing the member read would not.
    /// </summary>
    internal OperationVerdict ComputePropertyMatch(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Error
            ? OperationVerdict.Refused($"Member of '{type.Name}' cannot be read in a property pattern: its type is unknown.")
            : OperationVerdict.Modelled;

    /// <summary>
    /// A positional pattern <c>x is (a, b)</c>: a tuple's items, or what the record's compiler-written <c>Deconstruct</c>
    /// gives (#203), behind the same gate as deconstruction. Which <c>Deconstruct</c> the compiler bound is the call site's
    /// to check, as for <c>var (a, b) = x</c>.
    /// </summary>
    internal OperationVerdict ComputePositionalMatch(INamedTypeSymbol type) =>
        type.IsTupleType
            ? (_types.TryGetComposite(type, out _) ? OperationVerdict.Modelled : OperationVerdict.Refused(PositionalTupleOnlyReason))
            : Classify(type).Deconstruct;

    /// <summary>
    /// <c>x is T</c> where the subject has the static type <paramref name="type"/>. A value of the subject's own type is
    /// matched by what the model holds for it (null for a string, a nullable or a modelled reference type; always for a
    /// value type or a non-nullable reference). Whether the operand is that type, and whether a possibly-null subject has
    /// a null in the model, are the call site's to check.
    /// </summary>
    internal OperationVerdict ComputeTypeTest(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Error
            ? OperationVerdict.Refused($"Unsupported type pattern on '{type.Name}' in specification or body.")
            : OperationVerdict.Modelled;

    // ----- Shared symbol helpers ------------------------------------------------------------------------------------

    /// <summary>An operator written by the user (not synthesized for a record, not part of the framework).</summary>
    internal static bool IsUserDeclaredOperator(IMethodSymbol op)
    {
        if (op.MethodKind != MethodKind.UserDefinedOperator || op.Parameters.Length != 2)
        {
            return false;
        }
        return IsUserDeclared(op) && !DotNetIdentity.Declares(op.ContainingType);
    }

    /// <summary>
    /// True when a person wrote this member: it is not compiler-synthesized, in this compilation or in metadata. A member
    /// read from metadata is the compiler's only when its assembly records it so (#250): <c>[CompilerGenerated]</c>, which
    /// anyone can write, does not count, and a member of .NET is never the compiler's to model.
    /// </summary>
    internal static bool IsUserDeclared(IMethodSymbol method)
    {
        if (method.IsImplicitlyDeclared)
        {
            return false;
        }
        return method.DeclaringSyntaxReferences.Length > 0 ||
               !Verifiable.Shared.CheckedCodeRules.IsRecordedCompilerWritten(method);
    }

    /// <summary>
    /// Whether <paramref name="type"/> is declared in .NET: decided by the identity of its assembly (its name and the key
    /// it is signed with, <see cref="Verifiable.Shared.CheckedCodeRules.IsFrameworkAssembly"/>), never by its namespace,
    /// which anyone may declare a type in (#250). A type of this compilation is never the framework's.
    /// </summary>
    internal static bool IsFrameworkType(ITypeSymbol type) => DotNetIdentity.Declares(type);

    internal static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n ? n.TypeArguments[0] : type;

    /// <summary>The <c>Equals</c> a user wrote on <paramref name="type"/> (taking the type or <c>object</c>), if any.</summary>
    internal static IMethodSymbol? FindUserEquals(INamedTypeSymbol type) => UserEqualsMethods(type).FirstOrDefault();

    /// <summary>Every <c>Equals</c> a user wrote on <paramref name="type"/> taking the type or <c>object</c>.</summary>
    internal static List<IMethodSymbol> UserEqualsMethods(INamedTypeSymbol type) =>
        type.GetMembers("Equals").OfType<IMethodSymbol>().Where(IsUserEquals).ToList();

    /// <summary>
    /// True for an instance <c>Equals</c> a user wrote (not the compiler's, not the framework's) that takes its own type
    /// or <c>object</c>: the method <c>x.Equals(y)</c> and the equality of every containing record and struct run.
    /// </summary>
    internal static bool IsUserEquals(IMethodSymbol m) =>
        m is { Name: "Equals", IsStatic: false, Parameters.Length: 1, ContainingType: { } type } && IsUserDeclared(m) &&
        !DotNetIdentity.Declares(type) && !VerifiableSymbolHelpers.IsConstrainedStruct(type) &&
        (SymbolEqualityComparer.Default.Equals(UnwrapNullable(m.Parameters[0].Type), type) ||
         m.Parameters[0].Type.SpecialType == SpecialType.System_Object);

    /// <summary>The <c>==</c> and <c>!=</c> a user declared on <paramref name="type"/>.</summary>
    internal static List<IMethodSymbol> UserEqualityOperators(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m.Name is "op_Equality" or "op_Inequality" && IsUserDeclaredOperator(m))
            .ToList();
}
