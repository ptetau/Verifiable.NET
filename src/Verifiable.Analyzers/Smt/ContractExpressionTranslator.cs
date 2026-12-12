using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers.Smt;

internal sealed class ContractLoweringException(string message) : Exception(message);

internal sealed record SmtTypedTerm(string Term, ITypeSymbol Type);

internal sealed class ContractExpressionTranslator
{
    private readonly Compilation _compilation;
    private readonly SmtTypeSystem _types;

    public ContractExpressionTranslator(Compilation compilation, SmtTypeSystem types)
    {
        _compilation = compilation;
        _types = types;
    }

    /// <remarks>
    /// A stored member of a composite is found by <paramref name="member"/>, the symbol the compiler bound, when it is
    /// given: a type can store two members of one name (#249). Known only by its name, a member that two slots share is
    /// refused (<see cref="SmtCompositeInfo.SlotNamed"/>).
    /// </remarks>
    public SmtTypedTerm? TryTranslateMemberOnReceiver(SmtTypedTerm receiver, string memberName, ISymbol? member = null)
    {
        if (receiver.Type.SpecialType == SpecialType.System_String && memberName == "Length")
        {
            return IntResult($"(ite (= {receiver.Term} str-null) 0 (str.len (str-text {receiver.Term})))");
        }

        if (memberName == "Length" &&
            SmtTypeSystem.TryGetConstrainedUnderlying(receiver.Type, out var strUnder) &&
            strUnder!.SpecialType == SpecialType.System_String)
        {
            var unwrapped = UnwrapRefinedIfApplicable(receiver);
            return IntResult($"(ite (= {unwrapped.Term} str-null) 0 (str.len (str-text {unwrapped.Term})))");
        }

        if (_types.TryGetSequenceInfo(receiver.Type, out _, out var seqId, out _, out var isImmArr))
        {
            if (isImmArr && memberName == "IsDefault")
            {
                return new SmtTypedTerm($"(seq_is_default_{seqId} {receiver.Term})", _compilation.GetSpecialType(SpecialType.System_Boolean));
            }
            if (isImmArr && memberName == "IsDefaultOrEmpty")
            {
                return new SmtTypedTerm($"(or (seq_is_default_{seqId} {receiver.Term}) (= (seq_count_{seqId} {receiver.Term}) 0))", _compilation.GetSpecialType(SpecialType.System_Boolean));
            }
            if (memberName == "IsEmpty")
            {
                return new SmtTypedTerm($"(= (seq_count_{seqId} {receiver.Term}) 0)", _compilation.GetSpecialType(SpecialType.System_Boolean));
            }
        }

        if (_types.TryGetNullableInfo(receiver.Type, out _, out var optId, out var innerType))
        {
            if (memberName == "HasValue")
                return new SmtTypedTerm($"(not (= {receiver.Term} opt-none-{optId}))", _compilation.GetSpecialType(SpecialType.System_Boolean));
            if (memberName == "Value")
                return new SmtTypedTerm($"(opt-val-{optId} {receiver.Term})", innerType!);
        }

        var calKind = CalendarArithmetic.Classify(receiver.Type);
        if (calKind != CalendarTypeKind.None)
        {
            var calTerm = TryTranslateCalendarMember(receiver, calKind, memberName);
            if (calTerm is not null)
            {
                return calTerm;
            }
        }

        if (_types.TryGetComposite(receiver.Type, out var comp))
        {
            var field = member is not null
                ? comp!.SlotOf(member)
                : comp!.SlotNamed(memberName, $"Reading '{receiver.Type.Name}.{memberName}'");
            if (field is not null)
            {
                return new SmtTypedTerm($"({field.AccessorName} {receiver.Term})", field.Type);
            }
        }

        return null;
    }

    /// <summary>
    /// The size of an immutable collection (a dictionary's or set's <c>Count</c>, a list's <c>Count</c>, an array's <c>Length</c>
    /// or <c>Count</c>) as the SMT Int the collection model keeps, or null when <paramref name="memberName"/> is not its size.
    /// It is an Int in every mode: <c>CfgSsaLowerer.SizeAsInt</c> gives it the sort of the scope's <c>int</c> (#184).
    /// </summary>
    public string? TryTranslateCollectionSize(SmtTypedTerm receiver, string memberName)
    {
        if (_types.TryGetDictionaryInfo(receiver.Type, out _, out var dictId, out _, out _) && memberName == "Count")
            return $"(map_count_{dictId} {receiver.Term})";
        if (_types.TryGetSequenceInfo(receiver.Type, out _, out var seqId, out _, out _) && memberName is "Count" or "Length")
            return $"(seq_count_{seqId} {receiver.Term})";
        if (_types.TryGetSetInfo(receiver.Type, out _, out var setId, out _) && memberName == "Count")
            return $"(set_count_{setId} {receiver.Term})";
        return null;
    }

    /// <summary>An <c>int</c>-typed result computed as an SMT Int (a length, a count), as the <c>int</c> sort of the scope.</summary>
    private SmtTypedTerm IntResult(string intTerm)
    {
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        return new SmtTypedTerm(IntToTargetInt(intTerm, intType), intType);
    }

    private SmtTypedTerm? TryTranslateCalendarMember(SmtTypedTerm receiver, CalendarTypeKind kind, string memberName)
    {
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        var longType = _compilation.GetSpecialType(SpecialType.System_Int64);
        var doubleType = _compilation.GetSpecialType(SpecialType.System_Double);
        var dayOfWeekType = _compilation.GetTypeByMetadataName("System.DayOfWeek") ?? (ITypeSymbol)intType;
        var timeSpanType = _compilation.GetTypeByMetadataName("System.TimeSpan") ?? (ITypeSymbol)longType;
        var dateTimeType = _compilation.GetTypeByMetadataName("System.DateTime");

        switch (kind)
        {
            case CalendarTypeKind.DateOnly:
                if (memberName == "DayNumber")
                    return new SmtTypedTerm(IntToTargetInt(receiver.Term, intType), intType);
                if (memberName == "DayOfWeek")
                    return new SmtTypedTerm($"(mod (+ {receiver.Term} 1) 7)", dayOfWeekType);
                if (DateComponent(receiver.Term, memberName) is { } dateOnlyPart)
                    return new SmtTypedTerm(IntToTargetInt(dateOnlyPart, intType), intType);
                break;

            case CalendarTypeKind.TimeOnly:
                if (memberName == "Ticks")
                    return new SmtTypedTerm(IntToTargetInt(receiver.Term, longType), longType);
                if (TimeComponentOf(receiver.Term, memberName) is { } timeOnlyPart)
                    return new SmtTypedTerm(IntToTargetInt(timeOnlyPart, intType), intType);
                break;

            case CalendarTypeKind.DateTime:
                if (memberName == "Ticks")
                    return new SmtTypedTerm(IntToTargetInt(receiver.Term, longType), longType);
                if (memberName == "Date")
                    return new SmtTypedTerm($"(* (div {receiver.Term} {CalendarArithmetic.TicksPerDay}) {CalendarArithmetic.TicksPerDay})", receiver.Type);
                if (memberName == "TimeOfDay")
                    return new SmtTypedTerm($"(mod {receiver.Term} {CalendarArithmetic.TicksPerDay})", timeSpanType);
                if (memberName == "DayOfWeek")
                    return new SmtTypedTerm($"(mod (+ (div {receiver.Term} {CalendarArithmetic.TicksPerDay}) 1) 7)", dayOfWeekType);
                if (DateTimeComponent(receiver.Term, memberName) is { } dateTimePart)
                    return new SmtTypedTerm(IntToTargetInt(dateTimePart, intType), intType);
                break;

            case CalendarTypeKind.DateTimeOffset:
                if (memberName == "UtcTicks")
                    return new SmtTypedTerm(IntToTargetInt($"(dto_utc_ticks {receiver.Term})", longType), longType);
                if (memberName == "Offset")
                    return new SmtTypedTerm($"(dto_offset_ticks {receiver.Term})", timeSpanType);
                if (memberName == "Ticks")
                    return new SmtTypedTerm(IntToTargetInt($"(+ (dto_utc_ticks {receiver.Term}) (dto_offset_ticks {receiver.Term}))", longType), longType);
                if (memberName == "DayOfWeek")
                    return new SmtTypedTerm($"(mod (+ (div (+ (dto_utc_ticks {receiver.Term}) (dto_offset_ticks {receiver.Term})) {CalendarArithmetic.TicksPerDay}) 1) 7)", dayOfWeekType);
                {
                    // The clock time (UTC plus the offset) is what DateTime, Year, Hour... of a DateTimeOffset read; UtcDateTime is the UTC one.
                    var local = KnownClock?.Invoke(receiver.Term) ?? $"(+ (dto_utc_ticks {receiver.Term}) (dto_offset_ticks {receiver.Term}))";
                    if (memberName == "UtcDateTime" && dateTimeType is not null)
                        return new SmtTypedTerm($"(dto_utc_ticks {receiver.Term})", dateTimeType);
                    if (memberName == "DateTime" && dateTimeType is not null)
                        return new SmtTypedTerm(local, dateTimeType);
                    if (DateTimeComponent(local, memberName) is { } offsetPart)
                        return new SmtTypedTerm(IntToTargetInt(offsetPart, intType), intType);
                }
                break;

            case CalendarTypeKind.TimeSpan:
                if (memberName == "Ticks")
                    return new SmtTypedTerm(IntToTargetInt(receiver.Term, longType), longType);
                if (memberName == "Days")
                    return new SmtTypedTerm(IntToTargetInt(SmtTruncDiv(receiver.Term, CalendarArithmetic.TicksPerDay), intType), intType);
                if (memberName == "Hours")
                    return new SmtTypedTerm(IntToTargetInt(SmtTruncRem(SmtTruncDiv(receiver.Term, CalendarArithmetic.TicksPerHour), 24), intType), intType);
                if (memberName == "Minutes")
                    return new SmtTypedTerm(IntToTargetInt(SmtTruncRem(SmtTruncDiv(receiver.Term, CalendarArithmetic.TicksPerMinute), 60), intType), intType);
                if (memberName == "Seconds")
                    return new SmtTypedTerm(IntToTargetInt(SmtTruncRem(SmtTruncDiv(receiver.Term, CalendarArithmetic.TicksPerSecond), 60), intType), intType);
                if (memberName == "Milliseconds")
                    return new SmtTypedTerm(IntToTargetInt(SmtTruncRem(SmtTruncDiv(receiver.Term, CalendarArithmetic.TicksPerMillisecond), 1000), intType), intType);
                if (memberName == "TotalDays")
                    return new SmtTypedTerm(TicksOver(receiver.Term, CalendarArithmetic.TicksPerDay), doubleType);
                if (memberName == "TotalHours")
                    return new SmtTypedTerm(TicksOver(receiver.Term, CalendarArithmetic.TicksPerHour), doubleType);
                if (memberName == "TotalMinutes")
                    return new SmtTypedTerm(TicksOver(receiver.Term, CalendarArithmetic.TicksPerMinute), doubleType);
                if (memberName == "TotalSeconds")
                    return new SmtTypedTerm(TicksOver(receiver.Term, CalendarArithmetic.TicksPerSecond), doubleType);
                if (memberName == "TotalMilliseconds")
                    return new SmtTypedTerm(TotalMilliseconds(receiver.Term), doubleType);
                if (memberName == "Microseconds")
                    return new SmtTypedTerm(IntToTargetInt(SmtTruncRem(SmtTruncDiv(receiver.Term, CalendarArithmetic.TicksPerMicrosecond), 1000), intType), intType);
                if (memberName == "Nanoseconds")
                    return new SmtTypedTerm(IntToTargetInt($"(* {SmtTruncRem(receiver.Term, CalendarArithmetic.TicksPerMicrosecond)} 100)", intType), intType);
                if (memberName == "TotalMicroseconds")
                    return new SmtTypedTerm(TicksOver(receiver.Term, CalendarArithmetic.TicksPerMicrosecond), doubleType);
                if (memberName == "TotalNanoseconds")
                    return new SmtTypedTerm($"(fp.mul {SmtFloat.Rne} ({SmtFloat.ToFp(SmtFloat.Double)} {SmtFloat.Rne} (to_real {receiver.Term})) {SmtFloat.Literal(100.0)})", doubleType);
                break;
        }

        return null;
    }

    /// <summary>
    /// <c>Year</c>, <c>Month</c>, <c>Day</c> and <c>DayOfYear</c> of the day number <paramref name="dayNumber"/> (proleptic Gregorian,
    /// <see cref="CalendarArithmetic.GregorianFunctions"/>), as an SMT Int; null for any other member.
    /// </summary>
    private string? DateComponent(string dayNumber, string memberName)
    {
        if (memberName is not ("Year" or "Month" or "Day" or "DayOfYear"))
        {
            return null;
        }

        _types.EnsureGregorianFunctions();
        if (DateDecomposer?.Invoke(dayNumber) == true)
        {
            return memberName switch
            {
                "Year" => $"(ver-cal-y {dayNumber})",
                "Month" => $"(ver-cal-m {dayNumber})",
                "Day" => $"(ver-cal-d {dayNumber})",
                _ => $"(+ (- {dayNumber} (ver-cal-days-before-year (ver-cal-y {dayNumber}))) 1)",
            };
        }

        return memberName switch
        {
            "Year" => $"(ver-cal-year {dayNumber})",
            "Month" => $"(ver-cal-month {dayNumber})",
            "Day" => $"(ver-cal-day {dayNumber})",
            _ => $"(+ (ver-cal-day-of-year0 {dayNumber}) 1)",
        };
    }

    /// <summary>
    /// Set by the lowerer: ties the date functions <c>ver-cal-y</c>, <c>-m</c>, <c>-d</c> to a day number (an assertion), and
    /// returns false where it cannot (inside a quantifier, or a term with a bound name), where the macros are used instead.
    /// </summary>
    public Func<string, bool>? DateDecomposer { get; set; }

    /// <summary>
    /// <c>Hour</c>, <c>Minute</c>, <c>Second</c>, <c>Millisecond</c>, <c>Microsecond</c> and <c>Nanosecond</c> of a time of day in
    /// ticks (0 to one day less a tick), as an SMT Int; null for any other member.
    /// </summary>
    private string? TimeComponentOf(string ticksOfDay, string memberName)
    {
        if (TimeComponent(ticksOfDay, memberName) is null)
        {
            return null;
        }

        return TimeOfDayDecomposer?.Invoke(ticksOfDay) == true ? TimePartFunction(ticksOfDay, memberName) : TimeComponent(ticksOfDay, memberName);
    }

    /// <summary>
    /// A date or time part of a tick count (a DateTime, or a DateTimeOffset's clock time): split into the day and the time of
    /// day by <c>ver-ticks-day</c> and <c>ver-ticks-tod</c> where the lowerer can tie them to the ticks, else by division.
    /// </summary>
    private string? DateTimeComponent(string ticks, string memberName)
    {
        if (memberName is not ("Year" or "Month" or "Day" or "DayOfYear") && TimeComponent(ticks, memberName) is null)
        {
            return null;
        }

        string day, timeOfDay;
        if (KnownTicksSplit?.Invoke(ticks) is { } known)
        {
            (day, timeOfDay) = known;
        }
        else
        {
            var split = TicksDecomposer?.Invoke(ticks) == true;
            day = split ? $"(ver-ticks-day {ticks})" : $"(div {ticks} {CalendarArithmetic.TicksPerDay})";
            timeOfDay = split ? $"(ver-ticks-tod {ticks})" : $"(mod {ticks} {CalendarArithmetic.TicksPerDay})";
        }

        return DateComponent(day, memberName) ?? TimeComponentOf(timeOfDay, memberName);
    }

    /// <summary>The part of a time of day as the function the lowerer ties to it (<see cref="CalendarArithmetic.TimeOfDayDecompositionAxiom"/>).</summary>
    internal static string? TimePartFunction(string ticksOfDay, string memberName) => memberName switch
    {
        "Hour" => $"(ver-time-h {ticksOfDay})",
        "Minute" => $"(ver-time-mi {ticksOfDay})",
        "Second" => $"(ver-time-s {ticksOfDay})",
        "Millisecond" => $"(ver-time-ms {ticksOfDay})",
        "Microsecond" => $"(ver-time-us {ticksOfDay})",
        "Nanosecond" => $"(* (ver-time-t {ticksOfDay}) 100)",
        _ => null,
    };

    /// <summary>Set by the lowerer: the day and time of day a tick-count term was built from (a constructor, AddMonths), if it was.</summary>
    public Func<string, (string Day, string TimeOfDay)?>? KnownTicksSplit { get; set; }

    /// <summary>Set by the lowerer: the clock-time term a DateTimeOffset term was built from, if it was.</summary>
    public Func<string, string?>? KnownClock { get; set; }

    /// <summary>Set by the lowerer: ties <c>ver-ticks-day</c> and <c>ver-ticks-tod</c> to a tick count; false where it cannot.</summary>
    public Func<string, bool>? TicksDecomposer { get; set; }

    /// <summary>Set by the lowerer: ties the <c>ver-time-*</c> parts to a time of day in ticks; false where it cannot.</summary>
    public Func<string, bool>? TimeOfDayDecomposer { get; set; }

    internal static string? TimeComponent(string ticksOfDay, string memberName) => memberName switch
    {
        "Hour" => $"(div {ticksOfDay} {CalendarArithmetic.TicksPerHour})",
        "Minute" => $"(mod (div {ticksOfDay} {CalendarArithmetic.TicksPerMinute}) 60)",
        "Second" => $"(mod (div {ticksOfDay} {CalendarArithmetic.TicksPerSecond}) 60)",
        "Millisecond" => $"(mod (div {ticksOfDay} {CalendarArithmetic.TicksPerMillisecond}) 1000)",
        "Microsecond" => $"(mod (div {ticksOfDay} {CalendarArithmetic.TicksPerMicrosecond}) 1000)",
        "Nanosecond" => $"(* (mod {ticksOfDay} {CalendarArithmetic.TicksPerMicrosecond}) 100)",
        _ => null,
    };

    /// <summary><c>TimeSpan.TotalDays</c> and the like: <c>(double)ticks / TicksPerUnit</c>, each step rounded.</summary>
    private static string TicksOver(string ticks, long ticksPerUnit) =>
        $"(fp.div {SmtFloat.Rne} ({SmtFloat.ToFp(SmtFloat.Double)} {SmtFloat.Rne} (to_real {ticks})) {SmtFloat.Literal((double)ticksPerUnit)})";

    /// <summary><c>TimeSpan.TotalMilliseconds</c>: as <see cref="TicksOver"/>, clamped to +-922337203685477 (long.MaxValue / 10000).</summary>
    private static string TotalMilliseconds(string ticks)
    {
        var raw = TicksOver(ticks, CalendarArithmetic.TicksPerMillisecond);
        var max = SmtFloat.Literal((double)(long.MaxValue / CalendarArithmetic.TicksPerMillisecond));
        var min = SmtFloat.Literal((double)(long.MinValue / CalendarArithmetic.TicksPerMillisecond));
        return $"(ite (fp.gt {raw} {max}) {max} (ite (fp.lt {raw} {min}) {min} {raw}))";
    }

    private string IntToTargetInt(string intTerm, ITypeSymbol targetType)
    {
        var sort = _types.GetSort(targetType);
        if (sort == "(_ BitVec 32)") return $"((_ int2bv 32) {intTerm})";
        if (sort == "(_ BitVec 64)") return $"((_ int2bv 64) {intTerm})";
        return intTerm;
    }

    private static string SmtTruncDiv(string x, long divisor) =>
        $"(ite (< {x} 0) (- (div (- {x}) {divisor})) (div {x} {divisor}))";

    private static string SmtTruncRem(string x, long divisor) =>
        $"(- {x} (* {divisor} {SmtTruncDiv(x, divisor)}))";

    public SmtTypedTerm UnwrapRefinedIfApplicable(SmtTypedTerm term)
    {
        if (SmtTypeSystem.TryGetConstrainedUnderlying(term.Type, out var underlying) &&
            _types.TryGetComposite(term.Type, out var comp) &&
            comp!.Fields.Count == 1)
        {
            return new SmtTypedTerm($"({comp.Fields[0].AccessorName} {term.Term})", underlying!);
        }

        return term;
    }

    /// <summary>
    /// <paramref name="target"/>, but with each part (a type argument, a tuple element, an array's element, at any depth)
    /// that <paramref name="source"/> does not say is not null taken as <paramref name="source"/> has it. A value converted
    /// to a type that differs only in the annotations of its parts (an <c>ImmutableList&lt;Square&gt;</c> from code where
    /// annotations are off, or an <c>ImmutableList&lt;Square?&gt;</c> under <c>!</c>, stored in an
    /// <c>ImmutableList&lt;Square&gt;</c>) still holds its parts as they are, and the type of a term is what the rules
    /// assumed of its parts come from (#268): so a part is not null by its type only where the type it was made with says
    /// so. Where it goes to a member, a parameter or a return, the goals of <c>CheckNestedNonNull</c> prove each such part.
    /// </summary>
    public ITypeSymbol PartsAsKnown(ITypeSymbol source, ITypeSymbol target, int depth = 0)
    {
        if (SymbolEqualityComparer.IncludeNullability.Equals(source, target))
        {
            return target;
        }

        // Past this depth the parts are not followed: the target's would be taken as known where the source says less (#319).
        if (depth > CfgSsaLowerer.MaxTypeArgumentDepth)
        {
            return CfgSsaLowerer.PartsAskMore(source, target, 0)
                ? throw new ContractLoweringException($"A '{source.ToDisplayString()}' is used as a '{target.ToDisplayString()}', whose parts nested more than {CfgSsaLowerer.MaxTypeArgumentDepth.ToString(CultureInfo.InvariantCulture)} levels deep are not null where the other's may be; parts that deep are not followed, so the conversion is refused rather than taken on trust.")
                : target;
        }

        switch (source, target)
        {
            case (IArrayTypeSymbol sourceArray, IArrayTypeSymbol targetArray):
                var element = PartAsKnown(sourceArray.ElementType, targetArray.ElementType, depth);
                return ReferenceEquals(element, targetArray.ElementType)
                    ? target
                    : _compilation.CreateArrayTypeSymbol(element, targetArray.Rank, element.NullableAnnotation).WithNullableAnnotation(target.NullableAnnotation);
            case (INamedTypeSymbol { IsTupleType: true } sourceTuple, INamedTypeSymbol { IsTupleType: true } targetTuple)
                when sourceTuple.TupleElements.Length == targetTuple.TupleElements.Length:
                var elements = targetTuple.TupleElements.Select((e, i) => PartAsKnown(sourceTuple.TupleElements[i].Type, e.Type, depth)).ToImmutableArray();
                if (elements.Select((e, i) => ReferenceEquals(e, targetTuple.TupleElements[i].Type)).All(same => same))
                {
                    return target;
                }

                return _compilation.CreateTupleTypeSymbol(
                    elements,
                    targetTuple.TupleElements.Select(e => e.IsExplicitlyNamedTupleElement ? e.Name : null).ToImmutableArray(),
                    elementNullableAnnotations: elements.Select(e => e.NullableAnnotation).ToImmutableArray()).WithNullableAnnotation(target.NullableAnnotation);
            case (INamedTypeSymbol { TypeArguments.Length: > 0, ContainingType: null } sourceNamed, INamedTypeSymbol { TypeArguments.Length: > 0, ContainingType: null } targetNamed)
                when sourceNamed.TypeArguments.Length == targetNamed.TypeArguments.Length &&
                     SymbolEqualityComparer.Default.Equals(sourceNamed.OriginalDefinition, targetNamed.OriginalDefinition):
                var arguments = targetNamed.TypeArguments.Select((a, i) => PartAsKnown(sourceNamed.TypeArguments[i], a, depth)).ToImmutableArray();
                if (arguments.Select((a, i) => ReferenceEquals(a, targetNamed.TypeArguments[i])).All(same => same))
                {
                    return target;
                }

                return targetNamed.OriginalDefinition.Construct(arguments, arguments.Select(a => a.NullableAnnotation).ToImmutableArray())
                    .WithNullableAnnotation(target.NullableAnnotation);
            default:
                return target;
        }
    }

    /// <summary>A part of <see cref="PartsAsKnown"/>: the target's, unless the target says it is not null and the source does not.</summary>
    private ITypeSymbol PartAsKnown(ITypeSymbol source, ITypeSymbol target, int depth)
    {
        var inner = PartsAsKnown(source, target, depth + 1);
        return !inner.IsValueType && inner.NullableAnnotation == NullableAnnotation.NotAnnotated && source.NullableAnnotation != NullableAnnotation.NotAnnotated
            ? inner.WithNullableAnnotation(source.NullableAnnotation)
            : inner;
    }

    public SmtTypedTerm ConvertTo(SmtTypedTerm value, ITypeSymbol targetType)
    {
        // A span or a memory is converted only from a string (to ReadOnlySpan<char>: a null string gives the empty span) or as itself (#203).
        // A conversion from an array or an ArraySegment, or to an object or an interface, is not modelled.
        if ((SmtTypeSystem.IsSpanOrMemory(targetType) || SmtTypeSystem.IsSpanOrMemory(value.Type)) &&
            !SymbolEqualityComparer.Default.Equals(value.Type, targetType))
        {
            if (value.Type.SpecialType == SpecialType.System_String && SmtTypeSystem.IsCharSpanOrMemory(targetType) &&
                string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(targetType.OriginalDefinition), "System.ReadOnlySpan<T>", StringComparison.Ordinal))
            {
                return new SmtTypedTerm($"(ite (= {value.Term} str-null) (str-val \"\") {value.Term})", targetType);
            }

            throw new ContractLoweringException($"The conversion of '{value.Type.ToDisplayString()}' to '{targetType.ToDisplayString()}' is not modelled; a ReadOnlySpan<char> is made from a string, and a span or memory from ImmutableArray<T>.AsSpan() or AsMemory().");
        }

        var srcSort = _types.GetSort(value.Type);
        var dstSort = _types.GetSort(targetType);
        if (srcSort == dstSort)
        {
            return new SmtTypedTerm(value.Term, PartsAsKnown(value.Type, targetType, 0));
        }

        // A class seen as one of its base classes (#243): null stays null, and an object keeps the base class's fields.
        if (_types.IsProperBaseClass(value.Type, targetType))
        {
            return new SmtTypedTerm(_types.Upcast(value.Term, value.Type, targetType), targetType);
        }

        // A cast to a derived class tests the runtime type and throws when it is something else; the model of a value of
        // the base class holds neither the runtime type nor the fields a derived class adds.
        if (_types.IsProperBaseClass(targetType, value.Type))
        {
            throw new ContractLoweringException(
                $"The conversion of '{value.Type.Name}' to its derived class '{targetType.Name}' is not modelled: it depends on the runtime type of the value, " +
                $"which the model of a '{value.Type.Name}' does not hold. Take a '{targetType.Name}' where the value is made.");
        }

        // A string seen through an interface or object (IEquatable<string>, object) is still the same VerStr
        // value, so keep its type: the null state and the string operations must not be lost.
        if (value.Type.SpecialType == SpecialType.System_String &&
            (targetType.TypeKind == TypeKind.Interface || targetType.SpecialType == SpecialType.System_Object))
        {
            return value;
        }

        // An ImmutableList<T> or ImmutableArray<T> seen through IReadOnlyList<T> or IImmutableList<T> is still that
        // collection, so it keeps its type and its model; only a value that is known through the interface alone is
        // opaque (#152).
        if (CfgSsaLowerer.IsOpenSequenceInterface(targetType) && _types.TryGetSequenceInfo(value.Type, out _, out _, out _))
        {
            return value;
        }

        if (_types.TryGetNullableInfo(targetType, out _, out var optId, out var innerType))
        {
            if (value.Term == "str-null" || value.Term.StartsWith("opt-none-", StringComparison.Ordinal))
            {
                return new SmtTypedTerm($"opt-none-{optId}", targetType);
            }
            var inner = ConvertTo(value, innerType!);
            return new SmtTypedTerm($"(opt-some-{optId} {inner.Term})", targetType);
        }

        if (SmtTypeSystem.TryGetConstrainedUnderlying(value.Type, out _))
        {
            var unwrapped = UnwrapRefinedIfApplicable(value);
            if (!SymbolEqualityComparer.Default.Equals(unwrapped.Type, value.Type))
            {
                return ConvertTo(unwrapped, targetType);
            }
        }

        if ((SmtFloat.IsFloatSort(dstSort) || SmtFloat.IsFloatSort(srcSort)) && IsNumericSort(srcSort) && IsNumericSort(dstSort))
        {
            return new SmtTypedTerm(ConvertFloat(value.Term, srcSort, dstSort, value.Type, targetType), targetType);
        }

        if (dstSort == "Real")
        {
            if (srcSort == "Int")
            {
                return new SmtTypedTerm($"(to_real {value.Term})", targetType);
            }
            if (srcSort == "(_ BitVec 32)")
            {
                return new SmtTypedTerm($"(to_real {BitVecToInt(value.Term, 32)})", targetType);
            }
            if (srcSort == "(_ BitVec 64)")
            {
                return new SmtTypedTerm($"(to_real {BitVecToInt(value.Term, 64)})", targetType);
            }
        }

        if (dstSort == "Int")
        {
            if (srcSort == "(_ BitVec 32)")
                return new SmtTypedTerm(BitVecToInt(value.Term, 32), targetType);
            if (srcSort == "(_ BitVec 64)")
                return new SmtTypedTerm(BitVecToInt(value.Term, 64), targetType);
            if (srcSort == "Real")
                return new SmtTypedTerm(TruncateToInt(value.Term), targetType);
        }

        if (dstSort == "(_ BitVec 32)")
        {
            if (srcSort == "Int")
                return new SmtTypedTerm($"((_ int2bv 32) {value.Term})", targetType);
            if (srcSort == "(_ BitVec 64)")
                return new SmtTypedTerm($"((_ extract 31 0) {value.Term})", targetType);
            if (srcSort == "Real")
                return new SmtTypedTerm($"((_ int2bv 32) {TruncateToInt(value.Term)})", targetType);
        }

        if (dstSort == "(_ BitVec 64)")
        {
            if (srcSort == "(_ BitVec 32)")
                return new SmtTypedTerm($"((_ sign_extend 32) {value.Term})", targetType);
            if (srcSort == "Int")
                return new SmtTypedTerm($"((_ int2bv 64) {value.Term})", targetType);
            if (srcSort == "Real")
                return new SmtTypedTerm($"((_ int2bv 64) {TruncateToInt(value.Term)})", targetType);
        }

        // Tuples that differ only in element names or element types (`(a, b)` returned as `(int X, int Y)`)
        // get different sorts, so convert element by element, as C# does.
        if (value.Type is INamedTypeSymbol { IsTupleType: true } &&
            targetType is INamedTypeSymbol { IsTupleType: true } &&
            _types.TryGetComposite(value.Type, out var srcTuple) &&
            _types.TryGetComposite(targetType, out var dstTuple) &&
            srcTuple!.Fields.Count == dstTuple!.Fields.Count)
        {
            if (dstTuple.Fields.Count == 0)
            {
                return new SmtTypedTerm(dstTuple.ConstructorName, targetType);
            }

            var elems = new System.Collections.Generic.List<string>(dstTuple.Fields.Count);
            for (var i = 0; i < dstTuple.Fields.Count; i++)
            {
                var src = srcTuple.Fields[i];
                elems.Add(ConvertTo(new SmtTypedTerm($"({src.AccessorName} {value.Term})", src.Type), dstTuple.Fields[i].Type).Term);
            }

            return new SmtTypedTerm($"({dstTuple.ConstructorName} {string.Join(" ", elems)})", targetType);
        }

        return new SmtTypedTerm(value.Term, targetType);
    }

    public (string Left, string Right, ITypeSymbol UnifiedType) UnifyNumericPair(SmtTypedTerm left, SmtTypedTerm right)
    {
        left = UnwrapRefinedIfApplicable(left);
        right = UnwrapRefinedIfApplicable(right);

        var ls = _types.GetSort(left.Type);
        var rs = _types.GetSort(right.Type);
        if (ls == rs)
        {
            return (left.Term, right.Term, left.Type);
        }

        if (SmtFloat.IsFloatSort(ls) || SmtFloat.IsFloatSort(rs))
        {
            // C# converts the other operand to the floating-point type (an integer rounds to nearest; float widens to
            // double exactly). decimal never mixes with double or float without a cast.
            // System.Half mixes with nothing in C# (its conversions are explicit operator calls), so a pair with no
            // double or float in it is two Half values.
            var fpType = ls == SmtFloat.Double || rs == SmtFloat.Double
                ? _compilation.GetSpecialType(SpecialType.System_Double)
                : ls == SmtFloat.Single || rs == SmtFloat.Single
                    ? _compilation.GetSpecialType(SpecialType.System_Single)
                    : ls == SmtFloat.Half ? left.Type : right.Type;
            return (ConvertTo(left, fpType).Term, ConvertTo(right, fpType).Term, fpType);
        }

        if (ls == "Real" || rs == "Real")
        {
            var decType = left.Type.SpecialType == SpecialType.System_Decimal || right.Type.SpecialType == SpecialType.System_Decimal
                ? _compilation.GetSpecialType(SpecialType.System_Decimal)
                : _compilation.GetSpecialType(SpecialType.System_Double);
            return (ConvertTo(left, decType).Term, ConvertTo(right, decType).Term, decType);
        }

        if (ls == "(_ BitVec 64)" || rs == "(_ BitVec 64)")
        {
            var lType = _compilation.GetSpecialType(SpecialType.System_Int64);
            return (ConvertTo(left, lType).Term, ConvertTo(right, lType).Term, lType);
        }

        if (ls == "(_ BitVec 32)" || rs == "(_ BitVec 32)")
        {
            if (ls == "Int") return (left.Term, BitVecToInt(right.Term, 32), left.Type);
            if (rs == "Int") return (BitVecToInt(left.Term, 32), right.Term, right.Type);
        }

        return (left.Term, right.Term, left.Type);
    }

    public (string Left, string Right, ITypeSymbol UnifiedType) UnifyForComparison(SmtTypedTerm left, SmtTypedTerm right)
    {
        var ls = _types.GetSort(left.Type);
        var rs = _types.GetSort(right.Type);
        if (ls == rs) return (left.Term, right.Term, left.Type);

        if (_types.TryGetNullableInfo(left.Type, out _, out var lOptId, out _))
        {
            if (right.Term == "str-null" || right.Term.StartsWith("opt-none-", StringComparison.Ordinal))
                return (left.Term, $"opt-none-{lOptId}", left.Type);
            return (left.Term, ConvertTo(right, left.Type).Term, left.Type);
        }

        if (_types.TryGetNullableInfo(right.Type, out _, out var rOptId, out _))
        {
            if (left.Term == "str-null" || left.Term.StartsWith("opt-none-", StringComparison.Ordinal))
                return ($"opt-none-{rOptId}", right.Term, right.Type);
            return (ConvertTo(left, right.Type).Term, right.Term, right.Type);
        }

        var unwrappedLeft = UnwrapRefinedIfApplicable(left);
        var unwrappedRight = UnwrapRefinedIfApplicable(right);
        if (!SymbolEqualityComparer.Default.Equals(unwrappedLeft.Type, left.Type) ||
            !SymbolEqualityComparer.Default.Equals(unwrappedRight.Type, right.Type))
        {
            return UnifyForComparison(unwrappedLeft, unwrappedRight);
        }

        return UnifyNumericPair(left, right);
    }

    public string IntTermForIndex(SmtTypedTerm idx)
    {
        var sort = _types.GetSort(idx.Type);
        return sort switch
        {
            "(_ BitVec 32)" => BitVecToInt(idx.Term, 32),
            "(_ BitVec 64)" => BitVecToInt(idx.Term, 64),
            _ => idx.Term
        };
    }

    public string FormatIntLiteral(int val, int bitWidth)
    {
        if (!_types.UseBitVec)
        {
            return val < 0 ? $"(- {-((long)val)})" : val.ToString(CultureInfo.InvariantCulture);
        }

        if (bitWidth == 32)
        {
            var u = unchecked((uint)val);
            return $"(_ bv{u.ToString(CultureInfo.InvariantCulture)} 32)";
        }

        var ul = unchecked((ulong)(long)val);
        return $"(_ bv{ul.ToString(CultureInfo.InvariantCulture)} 64)";
    }

    public string FormatLongLiteral(long val)
    {
        if (!_types.UseBitVec)
        {
            if (val == long.MinValue) return "(- 9223372036854775808)";
            return val < 0 ? $"(- {(-val).ToString(CultureInfo.InvariantCulture)})" : val.ToString(CultureInfo.InvariantCulture);
        }

        var ul = unchecked((ulong)val);
        return $"(_ bv{ul.ToString(CultureInfo.InvariantCulture)} 64)";
    }

    public static string FormatDecimalLiteral(decimal value)
    {
        if (value == 0m) return "0.0";
        var bits = decimal.GetBits(value);
        var lo = (uint)bits[0];
        var mid = (uint)bits[1];
        var hi = (uint)bits[2];
        var flags = bits[3];
        var isNeg = (flags & unchecked((int)0x80000000)) != 0;
        var scale = (flags >> 16) & 0x7F;

        var mantissa = ((BigInteger)hi << 64) | ((BigInteger)mid << 32) | lo;
        string term;
        if (scale == 0)
        {
            term = mantissa.ToString(CultureInfo.InvariantCulture) + ".0";
        }
        else
        {
            var denom = BigInteger.Pow(10, scale);
            term = $"(/ {mantissa.ToString(CultureInfo.InvariantCulture)} {denom.ToString(CultureInfo.InvariantCulture)})";
        }

        return isNeg ? $"(- {term})" : term;
    }

    public static string FormatDoubleLiteral(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ContractLoweringException("Non-finite floating-point literals (NaN/Infinity) are not supported in SMT.");
        }
        if (value == 0.0) return "0.0";

        // Format via exact round-trip decimal string -> exact SMT rational
        var s = value.ToString("R", CultureInfo.InvariantCulture);
        if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec))
        {
            return FormatDecimalLiteral(dec);
        }

        // Fallback for very small/large doubles via binary exponent exact representation
        var bits = BitConverter.DoubleToInt64Bits(value);
        var isNeg = bits < 0;
        var expBits = (int)((bits >> 52) & 0x7FFL);
        var fracBits = bits & 0x000FFFFFFFFFFFFFL;
        BigInteger mantissa;
        int exp;
        if (expBits == 0)
        {
            mantissa = fracBits;
            exp = -1074;
        }
        else
        {
            mantissa = (1L << 52) | fracBits;
            exp = expBits - 1075;
        }

        string term;
        if (exp >= 0)
        {
            var num = mantissa << exp;
            term = num.ToString(CultureInfo.InvariantCulture) + ".0";
        }
        else
        {
            var denom = BigInteger.One << (-exp);
            term = $"(/ {mantissa.ToString(CultureInfo.InvariantCulture)} {denom.ToString(CultureInfo.InvariantCulture)})";
        }
        return isNeg ? $"(- {term})" : term;
    }

    /// <summary>
    /// Encodes a C# UTF-16 string as an SMT-LIB 2.6 string literal.
    /// Printable ASCII characters (except '"' and '\') are written directly;
    /// '"' is doubled as '""'; '\' and all non-printable or non-ASCII code units
    /// are encoded using SMT-LIB 2.6 \u{hex} escapes.
    /// </summary>
    public static string EscapeSmtString(string text)
    {
        var sb = new StringBuilder(text.Length + 2);
        sb.Append('"');
        foreach (var ch in text)
        {
            if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else if (ch == '\\')
            {
                sb.Append("\\u{5c}");
            }
            else if (ch >= 0x20 && ch <= 0x7E)
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append("\\u{").Append(((int)ch).ToString("x", CultureInfo.InvariantCulture)).Append('}');
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// A conversion to or from <c>double</c>/<c>float</c> that needs no check: from an integer (rounded to nearest, so
    /// exact for an int to double, rounded for a long past 2^53 or an int to float past 2^24) and between the two
    /// (float to double is exact, double to float rounds). Conversions that throw or have a value only within bounds
    /// (to an integer, to or from decimal) are lowered by <c>CfgSsaLowerer</c>, with their checks.
    /// </summary>
    private static string ConvertFloat(string term, string srcSort, string dstSort, ITypeSymbol srcType, ITypeSymbol dstType)
    {
        if (SmtFloat.IsFloatSort(dstSort))
        {
            if (SmtFloat.IsFloatSort(srcSort))
                return $"({SmtFloat.ToFp(dstSort)} {SmtFloat.Rne} {term})";
            if (srcSort == "Int")
                return $"({SmtFloat.ToFp(dstSort)} {SmtFloat.Rne} (to_real {term}))";
            if (IsBitVecSort(srcSort))
                return $"({SmtFloat.ToFp(dstSort)} {SmtFloat.Rne} {term})";
        }

        throw new ContractLoweringException($"Conversion from '{srcType}' to '{dstType}' is not modeled here.");
    }

    /// <summary>A real number converted to an integer the way C# does: toward zero (SMT <c>to_int</c> rounds down).</summary>
    public static string TruncateToInt(string realTerm) =>
        $"(ite (>= {realTerm} 0.0) (to_int {realTerm}) (- (to_int (- {realTerm}))))";

    private static bool IsNumericSort(string sort) =>
        sort is "Int" or "Real" || IsBitVecSort(sort) || SmtFloat.IsFloatSort(sort);

    public static bool IsBitVecSort(string sort) =>
        sort is "(_ BitVec 32)" or "(_ BitVec 64)";

    private static string BitVecToInt(string bvTerm, int width)
    {
        var zero = $"(_ bv0 {width})";
        return $"(ite (bvslt {bvTerm} {zero}) (- (bv2int (bvneg {bvTerm}))) (bv2int {bvTerm}))";
    }
}
