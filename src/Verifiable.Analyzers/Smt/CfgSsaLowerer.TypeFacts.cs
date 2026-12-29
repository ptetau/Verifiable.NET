using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>What a value is known to be from its type alone: ranges, non-null annotations, collection facts, IsValid rules and [Invariant] members.</summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// A verified method declared, with annotations, to return a non-nullable type parameter proved its return is not null
    /// where that type parameter's type argument is not nullable (VerifyNonNullReturn, #268).
    /// </summary>
    private void AssumeNonNullTypeParameterReturn(IMethodSymbol method, SmtTypedTerm retTerm)
    {
        if ((method.ReducedFrom ?? method).OriginalDefinition.ReturnType is ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.NotAnnotated } &&
            VerifiableSymbolHelpers.IsProved(method))
        {
            AssumeTypeParameterValueNotNull("true", retTerm);
        }
    }

    private readonly HashSet<ITypeSymbol> _assumptionsInProgress = new(SymbolEqualityComparer.Default);
    private int _assumptionDepth;
    /// <summary>How deep the walks of a value's type go: those that assume its shape, and those that prove its rules.</summary>
    private const int MaxAssumptionDepth = 16;

    /// <summary>
    /// How many walk levels deep the value now assumed of is, counted across <see cref="EmitTypeAssumptions"/> and
    /// <see cref="EmitOnDemandElementAssumptions"/>: a value's depth from where its walk began, plus one.
    /// </summary>
    private int _walkLevel;

    /// <summary>
    /// Whether the value now assumed of is deeper than the entry check walks (<see cref="CageEntryContract.MaxDepth"/>):
    /// only its shape is assumed, no fact that someone has to check (#402).
    /// </summary>
    private bool PastTheEntryCheck => _walkLevel > CageEntryContract.MaxDepth + 1;

    /// <summary>
    /// The rules of a parameter's type, assumed of it on entry. An <c>[AllowNull]</c> parameter may be null whatever its type
    /// says (its callers need not prove it is not), so that is not assumed of it (ng45).
    /// </summary>
    private void EmitParameterAssumptions(IParameterSymbol parameter, SmtTypedTerm value, Location loc)
    {
        var allowsNull = AllowsNull(parameter);
        if (allowsNull) _withoutNonNullAnnotations++;
        try
        {
            EmitTypeAssumptions(value, loc);
        }
        finally
        {
            if (allowsNull) _withoutNonNullAnnotations--;
        }
    }

    private void EmitTypeAssumptions(SmtTypedTerm value, Location loc)
    {
        // Cycle guard: a type that reaches itself through its fields (a delegate's Target, a recursive record) is
        // unfolded once per path and to a bounded depth, so the walk always ends.
        if (_assumptionDepth >= MaxAssumptionDepth || !_assumptionsInProgress.Add(value.Type))
        {
            return;
        }

        _assumptionDepth++;
        _walkLevel++;
        var mark = BeginPositionRecord();
        try
        {
            EmitTypeAssumptionsCore(value, loc);
            EndPositionRecord(value.Type, mark);
        }
        finally
        {
            _walkLevel--;
            _assumptionDepth--;
            _assumptionsInProgress.Remove(value.Type);
        }
    }

    /// <summary>
    /// When set, records the (type, kind) of every premise the prover assumes of a value that enters the member (while
    /// <see cref="_entryAssumptionDepth"/> is positive), for <c>CageEntryPositionTests</c> (#364). It reads <see cref="_assertionKinds"/> and
    /// changes nothing: with no recorder the two hooks below do nothing, and the assertions and their order are the same.
    /// </summary>
    internal AssumedPositionRecorder? PositionRecorder { get; set; }

    /// <summary>The indices of <see cref="_assertionKinds"/> that a nested walk has already recorded under its own type.</summary>
    private readonly HashSet<int> _recordedPositionIndices = [];

    private int BeginPositionRecord()
    {
        if (PositionRecorder is null)
        {
            return 0;
        }

        var mark = _assertionKinds.Count;
        _recordedPositionIndices.RemoveWhere(i => i >= mark);
        return mark;
    }

    private void EndPositionRecord(ITypeSymbol type, int mark)
    {
        if (PositionRecorder is null || _entryAssumptionDepth == 0)
        {
            return;
        }

        for (var i = mark; i < _assertionKinds.Count; i++)
        {
            if (_recordedPositionIndices.Add(i))
            {
                PositionRecorder.Record(type, _assertionKinds[i]);
            }
        }
    }

    /// <summary>
    /// While positive, <see cref="EmitTypeAssumptions"/> asserts only the shape of a value (integer ranges, collection
    /// counts), not the rules someone wrote (<c>IsValid</c>, <c>[Invariant]</c>): for the object a constructor is building.
    /// </summary>
    private int _withoutTypeRules;

    /// <summary>While positive, <see cref="EmitTypeAssumptions"/> does not assume non-nullable references are non-null.</summary>
    private int _withoutNonNullAnnotations;

    /// <summary>
    /// The term of a variable a loop carries round while its type's rules are assumed at the loop's head: it may be null
    /// whatever its type says, but its parts and fields are not null where their types say so (#347).
    /// </summary>
    private string? _mayBeNullTerm;

    /// <summary>Whether <paramref name="value"/> may be null whatever its type says (<see cref="_withoutNonNullAnnotations"/>, <see cref="_mayBeNullTerm"/>).</summary>
    private bool MayBeNullWhateverItsType(SmtTypedTerm value) =>
        _withoutNonNullAnnotations > 0 || string.Equals(value.Term, _mayBeNullTerm, StringComparison.Ordinal);

    /// <summary>Can a derived type or an implementation replace this member? (Interface members are virtual or abstract.)</summary>
    internal static bool IsOverridable(ISymbol member) =>
        !member.IsStatic && !member.IsSealed &&
        (member.IsVirtual || member.IsAbstract || member.IsOverride || member.ContainingType?.TypeKind == TypeKind.Interface);

    internal static bool IsExactType(ITypeSymbol? type) =>
        type is not null and not ITypeParameterSymbol && type.TypeKind != TypeKind.Interface && (type.IsSealed || type.IsValueType);

    /// <summary>
    /// The receiver's type when no other implementation can run: a sealed class or a struct, looked for through reference
    /// and boxing conversions (which keep the operand's term, or for an upcast to a base class its fields: see
    /// <see cref="SmtTypeSystem.TryUndoUpcast"/>). <paramref name="throughConversion"/> is true when it was
    /// found under a conversion, and <paramref name="throughUpcast"/> when one of them was an upcast to a base class.
    /// Null when the type that runs is not known.
    /// </summary>
    private ITypeSymbol? ExactReceiverType(IOperation instance, out bool throughConversion, out bool throughUpcast)
    {
        throughConversion = false;
        throughUpcast = false;
        var op = instance;
        while (true)
        {
            if (IsExactType(op.Type)) return op.Type;
            if (op is IConversionOperation { Conversion.IsUserDefined: false, Type.IsReferenceType: true } conv &&
                conv.Operand.Type is { } operandType && _types.GetSort(operandType) != _types.GetSort(conv.Type!))
            {
                throughConversion = true;
                throughUpcast |= _types.IsProperBaseClass(operandType, conv.Type!) || CheckedInterfaces.Is(conv.Type);
                op = conv.Operand;
                continue;
            }
            if (op is IParenthesizedOperation paren)
            {
                op = paren.Operand;
                continue;
            }
            return null;
        }
    }

    /// <summary>The member of <paramref name="exactType"/> that runs for <paramref name="member"/>: its implementation or most-derived override.</summary>
    internal static T? ExactImplementation<T>(ITypeSymbol exactType, T member) where T : class, ISymbol
    {
        if (member.ContainingType?.TypeKind == TypeKind.Interface)
            return exactType.FindImplementationForInterfaceMember(member) as T;
        for (var t = exactType; t is not null; t = t.BaseType)
        {
            foreach (var candidate in t.GetMembers(member.Name).OfType<T>())
            {
                for (ISymbol? m = candidate; m is not null; m = m switch { IMethodSymbol ms => ms.OverriddenMethod, IPropertySymbol ps => ps.OverriddenProperty, _ => null })
                {
                    if (SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, member.OriginalDefinition)) return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Whether <paramref name="op"/> reads an element of a list whose elements the model knows keep their type's not-null
    /// rule: one that came in with its type's rules (<see cref="TrustContainer"/>) or that a query made of items known not
    /// to be null (<see cref="KnowElements"/>), where the element type the list's type gives at that position says so. The
    /// fact is the one assumed where the element is read (<see cref="EmitElementAssumptionsIfTrusted"/>); a read inside a
    /// quantifier has no such fact of its own. C#'s analysis says nothing here (#268).
    /// </summary>
    private bool IsKnownNonNullElementRead(IOperation? op)
    {
        while (op is IConversionOperation { IsImplicit: true } or IParenthesizedOperation)
            op = op is IConversionOperation conv ? conv.Operand : ((IParenthesizedOperation)op).Operand;
        if (_withoutTypeRules > 0 || op is not IPropertyReferenceOperation { Property.IsIndexer: true, Instance: { } instance } ||
            !_loweredValues.TryGetValue(instance, out var container) ||
            !_types.TryGetSequenceInfo(container.Type, out _, out _, out var elemType, out _))
        {
            return false;
        }

        // The element of a collection at the depth of the entry check is past it: nothing says it is not null (#402).
        var known = _trustedContainers.TryGetValue(container.Term, out var depth) && depth < CageEntryContract.MaxDepth ? elemType
            : _knownElementContainers.TryGetValue(container.Term, out var proved) ? proved : null;
        return known is not null && IsAnnotatedNonNullReference(known);
    }

    /// <summary>A class or record type (modelled with a null case) that the nullable annotations say is not null.</summary>
    private bool IsAnnotatedNonNullReference(ITypeSymbol type)
    {
        if (!type.IsReferenceType || type.NullableAnnotation != NullableAnnotation.NotAnnotated || !_types.TryGetNullTerm(type, out _))
        {
            return false;
        }

        // A type parameter's values are not null only where its type argument is not nullable (#268).
        return type is not ITypeParameterSymbol typeParameter || TypeParameterIsNonNullable(typeParameter);
    }

    /// <summary>
    /// A static field or auto-property is known only to have its type (#145), but a non-nullable class type says it is
    /// not null, as for parameters and fields (#150); its other rules are not assumed.
    /// </summary>
    private void AssumeAnnotatedNotNull(SmtTypedTerm value, Location loc)
    {
        if (IsAnnotatedNonNullReference(value.Type)) AssumeNotNull(value, loc);
    }

    private void AssumeNotNull(SmtTypedTerm value, Location loc)
    {
        if (!PastTheEntryCheck && _types.TryGetNullTerm(value.Type, out var nullTerm))
        {
            AssumeEntryFact($"(not (= {value.Term} {nullTerm}))", PremiseKind.NonNullReference, $"{value.Type.Name} is not null", loc);
            _knownNonNullTerms.Add(value.Term);
        }
    }

    private void EmitTypeAssumptionsCore(SmtTypedTerm value, Location loc)
    {
        if (AssumeIntegralRange(value, loc)) return;

        // A value that comes in from outside (a parameter, a field of one, a call's result) with a non-nullable reference
        // type is taken to be non-null, as the nullable annotations say (#150). A constructor's own object is excluded:
        // its fields are still null until it stores them.
        if (IsAnnotatedNonNullReference(value.Type) && _withoutTypeRules == 0 && !MayBeNullWhateverItsType(value))
        {
            AssumeNotNull(value, loc);
        }

        if (TryAssumeTextOrIndexFacts(value, loc)) return;

        if (TryAssumeEnumCalendarOrNullableFacts(value, loc)) return;

        AssumeCollectionFacts(value, loc);

        if (TryAssumeResultPayload("true", value, loc)) return;

        if (SmtTypeSystem.TryGetIsValidMethod(value.Type, out var isValidMethod) &&
            SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, isValidMethod!, out var paramSym, out var isValidBody))
        {
            if (_withoutTypeRules > 0) return;
            AssumeIsValidRule(value, isValidMethod, paramSym, isValidBody, loc);
            return;
        }

        AssumeInvariantMembers(value, loc);

        AssumeFieldFacts(value, loc);
    }

    /// <summary>The facts of a char span, an Index, a Range or a string. False for any other type.</summary>
    private bool TryAssumeTextOrIndexFacts(SmtTypedTerm value, Location loc)
    {
        if (SmtTypeSystem.IsCharSpanOrMemory(value.Type))
        {
            // A span or memory of chars is a string that is never null (the span of a null string is empty), of at most Array.MaxLength
            // chars (#203); its characters are UTF-16 code units as a string's are.
            AssumeDomain($"(not (= {value.Term} str-null))", PremiseKind.SpanAxiom, $"{value.Type.Name} is never null", loc);
            AssumeDomain($"(<= (str.len (str-text {value.Term})) 2147483591)", PremiseKind.SpanAxiom, $"{value.Type.Name}.Length is at most Array.MaxLength", loc);
            if (CompilationUsesRegex())
            {
                AssumeDomain(RegexModel.BmpStringAssumption(value.Term), PremiseKind.StringAxiom, "string characters are UTF-16 code units", loc);
            }
            return true;
        }

        if (SmtTypeSystem.IsIndexType(value.Type))
        {
            AssumeDomain($"(and (<= (- 2147483648) {value.Term}) (<= {value.Term} 2147483647))", PremiseKind.IndexRange, "System.Index holds an int", loc);
            return true;
        }

        if (SmtTypeSystem.IsRangeType(value.Type))
        {
            AssumeDomain($"(and (<= (- 2147483648) (rng_start {value.Term})) (<= (rng_start {value.Term}) 2147483647) (<= (- 2147483648) (rng_end {value.Term})) (<= (rng_end {value.Term}) 2147483647))",
                PremiseKind.IndexRange, "System.Range holds two ints", loc);
            return true;
        }

        if (value.Type.SpecialType == SpecialType.System_String)
        {
            // A .NET string is a sequence of UTF-16 code units, but Z3's characters reach U+2FFFF; without this a
            // regex over a full-BMP class could be "refuted" by a character no string can hold.
            if (CompilationUsesRegex())
            {
                AssumeDomain(RegexModel.BmpStringAssumption(value.Term), PremiseKind.StringAxiom, "string characters are UTF-16 code units", loc);
            }
            return true;
        }

        return false;
    }

    /// <summary>The facts of an enum, a calendar value or a nullable value. False for any other type.</summary>
    private bool TryAssumeEnumCalendarOrNullableFacts(SmtTypedTerm value, Location loc)
    {
        if (value.Type.TypeKind == TypeKind.Enum &&
            TryGetIntegralBounds(value.Type, out var eMin, out var eMax, out _, out _))
        {
            AssumeDomain(
                $"(and (>= {value.Term} {CalendarArithmetic.FormatBigInt(eMin)}) (<= {value.Term} {CalendarArithmetic.FormatBigInt(eMax)}))",
                PremiseKind.EnumRange, $"{value.Type.Name} underlying range", loc);

            if (_withoutTypeRules == 0 && IsClosedEnum(value.Type, out _, out var closedVals))
            {
                AssumeEntryFact(BuildClosedEnumFormula(value.Term, closedVals),
                    PremiseKind.ClosedEnum, $"{value.Type.Name} declared members", loc);
            }
            return true;
        }

        var calKind = CalendarArithmetic.Classify(value.Type);
        if (calKind != CalendarTypeKind.None)
        {
            EmitCalendarAssumptions(value.Term, calKind, guardCond: null, loc);
            return true;
        }

        if (_types.TryGetNullableInfo(value.Type, out _, out var optId, out var optInner))
        {
            EmitOnDemandElementAssumptions(
                $"(not (= {value.Term} opt-none-{optId}))",
                new SmtTypedTerm($"(opt-val-{optId} {value.Term})", optInner!),
                loc);
            return true;
        }

        return false;
    }

    /// <summary>The facts of a dictionary, a sequence, a stack or queue, or a set: its count, and what its elements are known to be.</summary>
    private void AssumeCollectionFacts(SmtTypedTerm value, Location loc)
    {
        // A collection's facts hold when it is not null; one whose type does not say it is not null may be (#268).
        var collectionGuard = AssumeCollectionNonNullOrGuard(value, loc);
        if (_types.TryGetDictionaryInfo(value.Type, out _, out var dictId, out var kType, out var vType))
        {
            TrustContainer(value, depth: _walkLevel - 1);
            var kSort = _types.GetSort(kType!);
            EmitDictionaryValueAssumptions(value, dictId, kType!, vType!, guardCond: collectionGuard, loc);
            AssumeDomain(Guarded(collectionGuard, $"(>= (map_count_{dictId} {value.Term}) 0)"), PremiseKind.CollectionAxiom, $"{value.Type.Name}.Count >= 0", loc);
            AssumeDomain(Guarded(collectionGuard, $"(<= (map_count_{dictId} {value.Term}) 2147483647)"), PremiseKind.CollectionAxiom, $"{value.Type.Name}.Count fits an int", loc);
            AssumeDomain(Guarded(collectionGuard, $"(= (= (map_count_{dictId} {value.Term}) 0) (= (map_has_{dictId} {value.Term}) ((as const (Array {kSort} Bool)) false)))"), PremiseKind.CollectionAxiom, $"{value.Type.Name} empty consistency", loc);
        }
        else if (_types.TryGetSequenceInfo(value.Type, out _, out var seqId, out var seqElemType, out var isImmArr))
        {
            TrustContainer(value, depth: _walkLevel - 1);
            AssumeDomain(Guarded(collectionGuard, $"(>= (seq_count_{seqId} {value.Term}) 0)"), PremiseKind.CollectionAxiom, $"{value.Type.Name}.Count >= 0", loc);
            // An ImmutableArray holds an array, and no .NET array is longer than Array.MaxLength (0x7FFFFFC7), so its
            // Length + 1 never overflows an int (#184). A list's Count is only known to fit an int.
            if (isImmArr)
                AssumeDomain($"(<= (seq_count_{seqId} {value.Term}) 2147483591)", PremiseKind.CollectionAxiom, $"{value.Type.Name}.Length is at most Array.MaxLength", loc);
            else
                AssumeDomain(Guarded(collectionGuard, $"(<= (seq_count_{seqId} {value.Term}) 2147483647)"), PremiseKind.CollectionAxiom, $"{value.Type.Name}.Count fits an int", loc);
            EmitSequenceElementAssumptions(value, seqId, seqElemType!, guardCond: collectionGuard, loc);
            if (isImmArr)
            {
                AssumeDomain($"(=> (seq_is_default_{seqId} {value.Term}) (= (seq_count_{seqId} {value.Term}) 0))",
                    PremiseKind.CollectionAxiom, $"{value.Type.Name} default array has zero length", loc);
                if (_nonDefaultImmutableArrays)
                {
                    AssumeEntryFact($"(not (seq_is_default_{seqId} {value.Term}))",
                        PremiseKind.NonDefault, $"{value.Type.Name} is non-default", loc);
                }
            }
        }
        else if (_types.TryGetStackQueueInfo(value.Type, out _, out var sqId, out _, out _))
        {
            AssumeDomain(Guarded(collectionGuard, $"(>= (sq_count_{sqId} {value.Term}) 0)"), PremiseKind.CollectionAxiom, $"{value.Type.Name} size >= 0", loc);
        }
        else if (_types.TryGetSetInfo(value.Type, out _, out var setId, out var setElem))
        {
            var eSort = _types.GetSort(setElem!);
            AssumeDomain(Guarded(collectionGuard, $"(>= (set_count_{setId} {value.Term}) 0)"), PremiseKind.CollectionAxiom, $"{value.Type.Name}.Count >= 0", loc);
            AssumeDomain(Guarded(collectionGuard, $"(<= (set_count_{setId} {value.Term}) 2147483647)"), PremiseKind.CollectionAxiom, $"{value.Type.Name}.Count fits an int", loc);
            AssumeDomain(Guarded(collectionGuard, $"(= (= (set_count_{setId} {value.Term}) 0) (= (set_has_{setId} {value.Term}) ((as const (Array {eSort} Bool)) false)))"), PremiseKind.CollectionAxiom, $"{value.Type.Name} empty consistency", loc);
        }
    }

    /// <summary>The IsValid rule of a constrained type holds of the value.</summary>
    private void AssumeIsValidRule(SmtTypedTerm value, IMethodSymbol? isValidMethod, IParameterSymbol? paramSym, IOperation? isValidBody, Location loc)
    {
        try
        {
            SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _, out var typeDesc);
            var unwrapped = _translator.UnwrapRefinedIfApplicable(value);
            var valEnv = new BlockEnv();
            if (paramSym is not null) valEnv.Vars[paramSym] = unwrapped;
            var invTerm = LowerAssumedTypeRule(isValidBody!, valEnv);
            var declLoc = isValidMethod!.Locations.FirstOrDefault() ?? loc;
            AssumeEntryFact(invTerm.Term, PremiseKind.TypeAlias, $"{value.Type.Name}.IsValid", declLoc, typeDesc, TypeRuleClause(value.Type));
            // The rule holds wherever the value is read: what it says of a decimal's size and places too (#228).
            if (!PastTheEntryCheck && _assertionBinders.Count == 0 && _inQuantifierDepth == 0) RecordDecimalShapesFromPremise(invTerm.Term);
        }
        catch (ContractLoweringException ex)
        {
            _errors.Add(($"{value.Type.Name}.IsValid", loc, ex.Message));
        }
    }

    /// <summary>Each [Invariant] of the value's type holds of the value.</summary>
    private void AssumeInvariantMembers(SmtTypedTerm value, Location loc)
    {
        foreach (var invMember in _withoutTypeRules > 0 ? Enumerable.Empty<ISymbol>() : SmtTypeSystem.GetInvariantMembers(value.Type))
        {
            if (!SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, invMember, out _, out var invBody))
            {
                // An [Invariant] of another assembly that is not in its contract metadata (#104): constructing the type
                // here is refused (VER006), so values here come from that assembly and keep it; it is just not used.
                if (CrossAssemblyContractCache.IsForeign(_compilation, invMember)) continue;
                _errors.Add(($"{value.Type.Name}.{invMember.Name}", loc,
                    $"[Invariant] member '{invMember.Name}' must be a single-expression method or property."));
                continue;
            }

            using var invariantTypeArguments = _types.PushTypeArguments(invMember);
            try
            {
                var invDesc = SmtTypeSystem.GetInvariantDescription(invMember);
                var invEnv = new BlockEnv { ThisOverride = value };
                var invTerm = LowerAssumedTypeRule(invBody!, invEnv);
                var invLoc = invMember.Locations.FirstOrDefault() ?? loc;
                AssumeEntryFact(invTerm.Term, PremiseKind.TypeInvariant, $"[Invariant] {value.Type.Name}.{invMember.Name}", invLoc, invDesc, TypeRuleClause(invMember));
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add(($"{value.Type.Name}.{invMember.Name}", loc, ex.Message));
            }
        }
    }

    /// <summary>The facts of each stored field of the value.</summary>
    private void AssumeFieldFacts(SmtTypedTerm value, Location loc)
    {
        if (_types.TryGetComposite(value.Type, out var comp) &&
            !SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _))
        {
            foreach (var f in comp!.Fields)
            {
                var fieldTerm = new SmtTypedTerm($"({f.AccessorName} {value.Term})", f.Type);
                EmitTypeAssumptions(fieldTerm, loc);
                // The field is one level below the value: _walkLevel is its depth.
                if (_walkLevel <= CageEntryContract.MaxDepth) AssumeTypeParameterValueNotNull("true", fieldTerm);
                AssumeStringReadInFits(fieldTerm, "true", loc);
                if (f.IsNonDefault && !_nonDefaultImmutableArrays &&
                    _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
                    fIsImmArr)
                {
                    AssumeEntryFact($"(not (seq_is_default_{fSeqId} {fieldTerm.Term}))",
                        PremiseKind.NonDefault, $"[NonDefault] field '{value.Type.Name}.{f.Name}'", loc);
                }
            }

            AssumeCaseFacts("true", value, comp, loc);
        }
    }

    private void EmitCalendarAssumptions(string term, CalendarTypeKind kind, string? guardCond, Location loc)
    {
        void Emit(string formula, string label)
        {
            var f = guardCond is null ? formula : $"(=> {guardCond} {formula})";
            AssumeDomain(f, PremiseKind.CalendarAxiom, label, loc);
        }

        switch (kind)
        {
            case CalendarTypeKind.DateOnly:
                Emit($"(and (>= {term} {CalendarArithmetic.DateOnlyMinDayNumber}) (<= {term} {CalendarArithmetic.DateOnlyMaxDayNumber}))",
                    "DateOnly valid range");
                break;
            case CalendarTypeKind.DateTime:
                Emit($"(and (>= {term} {CalendarArithmetic.DateTimeMinTicks}) (<= {term} {CalendarArithmetic.DateTimeMaxTicks}))",
                    "DateTime valid tick range");
                break;
            case CalendarTypeKind.TimeSpan:
                Emit($"(and (>= {term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks)}) (<= {term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMaxTicks)}))",
                    "TimeSpan valid tick range");
                break;
            case CalendarTypeKind.TimeOnly:
                Emit($"(and (>= {term} 0) (<= {term} {CalendarArithmetic.TimeOnlyMaxTicks}))", "TimeOnly valid tick range");
                break;
            case CalendarTypeKind.DateTimeOffset:
                var utc = $"(dto_utc_ticks {term})";
                var off = $"(dto_offset_ticks {term})";
                Emit($"(and (>= {utc} {CalendarArithmetic.DateTimeMinTicks}) (<= {utc} {CalendarArithmetic.DateTimeMaxTicks}))",
                    "DateTimeOffset UTC tick range");
                Emit($"(and (>= {off} {CalendarArithmetic.FormatLongInt(-CalendarArithmetic.MaxOffsetTicks)}) (<= {off} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.MaxOffsetTicks)}) (= (mod {off} {CalendarArithmetic.TicksPerMinute}) 0))",
                    "DateTimeOffset offset bounds");
                Emit($"(and (>= (+ {utc} {off}) {CalendarArithmetic.DateTimeMinTicks}) (<= (+ {utc} {off}) {CalendarArithmetic.DateTimeMaxTicks}))",
                    "DateTimeOffset local tick range");
                break;
        }
    }

    private void EmitOnDemandElementAssumptions(string guardCond, SmtTypedTerm element, Location loc)
    {
        // Only the shape of a value is assumed while its type's rules are not (see _withoutTypeRules).
        if (_withoutTypeRules > 0) return;
        // A collection inside a value whose rules are assumed keeps its elements' rules too.
        TrustContainer(element, depth: _walkLevel);
        // Inside Spec.ForAll / Spec.Exists the element term mentions the bound index variable; a global assertion
        // about it would leave that variable unbound (Z3: unknown constant). Skipping it only drops an assumption, so it is sound.
        // A read in the term of a Spec.Sum is kept, so the sum can assume it at the indices it unfolds (#124).
        if (_inSpecQuantifierDepth > 0)
        {
            if (_sumElementReads.Count > 0) _sumElementReads.Peek().Add((guardCond, element, _walkLevel));
            return;
        }
        // Cycle guard: bounded depth, so a self-referential element type cannot unfold forever.
        if (_typeWalkDepth >= MaxAssumptionDepth) return;
        _typeWalkDepth++;
        _walkLevel++;
        _entryAssumptionDepth++;
        var mark = BeginPositionRecord();
        try
        {
            EmitOnDemandElementAssumptionsCore(guardCond, element, loc);
            EndPositionRecord(element.Type, mark);
        }
        finally
        {
            _entryAssumptionDepth--;
            _walkLevel--;
            _typeWalkDepth--;
        }
    }

    private void EmitOnDemandElementAssumptionsCore(string guardCond, SmtTypedTerm element, Location loc)
    {
        // An element first met too deep for its facts must still get them where it is met again nearer the top.
        var key = guardCond + "|" + element.Term + "|" + PastTheEntryCheck;
        if (!_emittedOnDemandKeys.Add(key)) return;

        if (TryAssumeGuardedEnumOrCalendarFacts(guardCond, element, loc)) return;

        if (TryAssumeWrappedPayload(guardCond, element, loc)) return;

        // An element or field of a non-nullable class or record type is not null, as its annotation says (#150).
        if (IsAnnotatedNonNullReference(element.Type) && _types.TryGetNullTerm(element.Type, out var elementNull))
        {
            AssumeEntryFact($"(=> {guardCond} (not (= {element.Term} {elementNull})))", PremiseKind.NonNullReference, $"{element.Type.Name} is not null", loc);
        }

        AssumeTypeParameterValueNotNull(guardCond, element);

        EmitCollectionElementAssumptions(guardCond, element, loc);
        if (_types.TryGetSequenceInfo(element.Type, out _, out var elSeqId, out var elElemType, out var elIsImmArr))
        {
            EmitSequenceElementAssumptions(element, elSeqId, elElemType!, guardCond, loc);
        }

        AssumeGuardedImmutableArrayFacts(guardCond, element, loc);

        if (SmtTypeSystem.TryGetIsValidMethod(element.Type, out var isValidMethod) &&
            SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, isValidMethod!, out var paramSym, out var isValidBody))
        {
            AssumeGuardedIsValidRule(guardCond, element, isValidMethod, paramSym, isValidBody, loc);
            return;
        }

        AssumeGuardedInvariantMembers(guardCond, element, loc);

        AssumeGuardedFieldFacts(guardCond, element, loc);
    }

    /// <summary>The facts of an element that wraps a payload: a <c>Nullable&lt;T&gt;</c> or a <c>Result</c>. False for any other type.</summary>
    private bool TryAssumeWrappedPayload(string guardCond, SmtTypedTerm element, Location loc) =>
        TryEmitNullableOnDemandAssumptions(guardCond, element, loc) || TryAssumeResultPayload(guardCond, element, loc);

    /// <summary>
    /// The facts of a <c>Result</c>: those of the <c>Value</c> of a success, and none of the <c>Error</c>, as the entry
    /// check demands (#403). False for any other type.
    /// </summary>
    private bool TryAssumeResultPayload(string guardCond, SmtTypedTerm value, Location loc)
    {
        if (value.Type is not INamedTypeSymbol named ||
            !string.Equals(Verifiable.Shared.CheckedCodeRules.ContractsDefinitionName(named), "Verifiable.Contracts.Result<T, TError>", StringComparison.Ordinal) ||
            !_types.TryGetComposite(named, out var composite))
        {
            return false;
        }

        var isSuccess = $"({composite!.Fields.First(f => f.Name == "IsSuccess").AccessorName} {value.Term})";
        var payload = composite.Fields.First(f => f.Name == "Value");
        EmitOnDemandElementAssumptions(
            string.Equals(guardCond, "true", StringComparison.Ordinal) ? isSuccess : CombineAnd(guardCond, isSuccess),
            new SmtTypedTerm($"({payload.AccessorName} {value.Term})", payload.Type),
            loc);
        return true;
    }

    /// <summary>The facts of an enum or a calendar value, under a guard. False for any other type.</summary>
    private bool TryAssumeGuardedEnumOrCalendarFacts(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (element.Type.TypeKind == TypeKind.Enum &&
            TryGetIntegralBounds(element.Type, out var eMin, out var eMax, out _, out _))
        {
            AssumeDomain(
                $"(=> {guardCond} (and (>= {element.Term} {CalendarArithmetic.FormatBigInt(eMin)}) (<= {element.Term} {CalendarArithmetic.FormatBigInt(eMax)})))",
                PremiseKind.EnumRange, $"{element.Type.Name} underlying range", loc);

            if (IsClosedEnum(element.Type, out _, out var closedVals))
            {
                AssumeEntryFact($"(=> {guardCond} {BuildClosedEnumFormula(element.Term, closedVals)})",
                    PremiseKind.ClosedEnum, $"{element.Type.Name} declared members", loc);
            }
            return true;
        }

        var calKind = CalendarArithmetic.Classify(element.Type);
        if (calKind != CalendarTypeKind.None)
        {
            EmitCalendarAssumptions(element.Term, calKind, guardCond, loc);
            return true;
        }

        return false;
    }

    /// <summary>An ImmutableArray element: its length is not negative, and the default array is empty.</summary>
    private void AssumeGuardedImmutableArrayFacts(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (_types.TryGetSequenceInfo(element.Type, out _, out var elSeqId, out _, out var elIsImmArr) && elIsImmArr)
        {
            AssumeDomain($"(=> {guardCond} (>= (seq_count_{elSeqId} {element.Term}) 0))",
                PremiseKind.CollectionAxiom, $"{element.Type.Name}.Count >= 0", loc);
            AssumeDomain($"(=> {guardCond} (=> (seq_is_default_{elSeqId} {element.Term}) (= (seq_count_{elSeqId} {element.Term}) 0)))",
                PremiseKind.CollectionAxiom, $"{element.Type.Name} default array has zero length", loc);
            if (_nonDefaultImmutableArrays)
            {
                AssumeEntryFact($"(=> {guardCond} (not (seq_is_default_{elSeqId} {element.Term})))",
                    PremiseKind.NonDefault, $"{element.Type.Name} is non-default", loc);
            }
        }
    }

    /// <summary>The IsValid rule of a constrained type holds of the element, under a guard.</summary>
    private void AssumeGuardedIsValidRule(string guardCond, SmtTypedTerm element, IMethodSymbol? isValidMethod, IParameterSymbol? paramSym, IOperation? isValidBody, Location loc)
    {
        try
        {
            SmtTypeSystem.TryGetConstrainedUnderlying(element.Type, out _, out var typeDesc);
            var unwrapped = _translator.UnwrapRefinedIfApplicable(element);
            var valEnv = new BlockEnv();
            if (paramSym is not null) valEnv.Vars[paramSym] = unwrapped;
            var invTerm = LowerAssumedTypeRule(isValidBody!, valEnv);
            var declLoc = isValidMethod!.Locations.FirstOrDefault() ?? loc;
            AssumeEntryFact($"(=> {guardCond} {invTerm.Term})", PremiseKind.TypeAlias, $"{element.Type.Name}.IsValid", declLoc, typeDesc, TypeRuleClause(element.Type));
        }
        catch (ContractLoweringException ex)
        {
            _errors.Add(($"{element.Type.Name}.IsValid", loc, ex.Message));
        }
    }

    /// <summary>Each [Invariant] of the element's type holds of the element, under a guard.</summary>
    private void AssumeGuardedInvariantMembers(string guardCond, SmtTypedTerm element, Location loc)
    {
        foreach (var invMember in SmtTypeSystem.GetInvariantMembers(element.Type))
        {
            if (!SmtTypeSystem.TryExtractSingleReturnOperation(_compilation, invMember, out _, out var invBody))
            {
                // An [Invariant] of another assembly that is not in its contract metadata (#104): constructing the type
                // here is refused (VER006), so values here come from that assembly and keep it; it is just not used.
                if (CrossAssemblyContractCache.IsForeign(_compilation, invMember)) continue;
                _errors.Add(($"{element.Type.Name}.{invMember.Name}", loc,
                    $"[Invariant] member '{invMember.Name}' must be a single-expression method or property."));
                continue;
            }

            using var invariantTypeArguments = _types.PushTypeArguments(invMember);
            try
            {
                var invDesc = SmtTypeSystem.GetInvariantDescription(invMember);
                var invEnv = new BlockEnv { ThisOverride = element };
                var invTerm = LowerAssumedTypeRule(invBody!, invEnv);
                var invLoc = invMember.Locations.FirstOrDefault() ?? loc;
                AssumeEntryFact($"(=> {guardCond} {invTerm.Term})", PremiseKind.TypeInvariant, $"[Invariant] {element.Type.Name}.{invMember.Name}", invLoc, invDesc, TypeRuleClause(invMember));
            }
            catch (ContractLoweringException ex)
            {
                _errors.Add(($"{element.Type.Name}.{invMember.Name}", loc, ex.Message));
            }
        }
    }

    /// <summary>The facts of each stored field of the element, under a guard.</summary>
    private void AssumeGuardedFieldFacts(string guardCond, SmtTypedTerm element, Location loc)
    {
        if (_types.TryGetComposite(element.Type, out var comp) &&
            !SmtTypeSystem.TryGetConstrainedUnderlying(element.Type, out _))
        {
            foreach (var f in comp!.Fields)
            {
                var fieldTerm = new SmtTypedTerm($"({f.AccessorName} {element.Term})", f.Type);
                EmitOnDemandElementAssumptions(guardCond, fieldTerm, loc);
                if (f.IsNonDefault && !_nonDefaultImmutableArrays &&
                    _types.TryGetSequenceInfo(f.Type, out _, out var fSeqId, out _, out var fIsImmArr) &&
                    fIsImmArr)
                {
                    AssumeEntryFact($"(=> {guardCond} (not (seq_is_default_{fSeqId} {fieldTerm.Term})))",
                        PremiseKind.NonDefault, $"[NonDefault] field '{element.Type.Name}.{f.Name}'", loc);
                }
            }

            AssumeCaseFacts(guardCond, element, comp, loc);
        }
    }

    /// <summary>
    /// The (type, kind) positions the prover assumed while it lowered members (<see cref="CfgSsaLowerer.PositionRecorder"/>): each
    /// premise made of a value that enters a member, under the type of the value it is about.
    /// </summary>
    internal sealed class AssumedPositionRecorder
    {
        private readonly HashSet<(string Type, string Kind)> _positions = [];

        /// <summary>The positions recorded, as (type key, premise kind).</summary>
        internal IReadOnlyCollection<(string Type, string Kind)> Positions => _positions;

        /// <summary>The key of a type: its fully qualified name, without nullable annotations.</summary>
        internal static string KeyOf(ITypeSymbol type) =>
            type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        internal void Record(ITypeSymbol type, string kind) => _positions.Add((KeyOf(type), kind));
    }
}
