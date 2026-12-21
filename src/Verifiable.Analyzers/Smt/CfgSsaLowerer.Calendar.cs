using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

internal sealed partial class CfgSsaLowerer
{
    private readonly Dictionary<string, string> _memoizedRoundTerms = new(StringComparer.Ordinal);

    private bool TryLowerDecimalRounding(
        IInvocationOperation inv,
        IReadOnlyList<SmtTypedTerm> argValues,
        Location loc,
        out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        var containing = method.ContainingType;
        if (containing is null) return false;

        var isDecimalOrMath = containing.SpecialType == SpecialType.System_Decimal ||
                              string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(containing.OriginalDefinition), "System.Math", StringComparison.Ordinal);
        if (!isDecimalOrMath || method.ReturnType.SpecialType != SpecialType.System_Decimal)
        {
            return false;
        }

        int decimals = 0;
        int mode = CalendarArithmetic.MidpointToEven;

        switch (method.Name)
        {
            case "Truncate" when argValues.Count == 1:
                mode = CalendarArithmetic.MidpointToZero;
                break;

            case "Floor" when argValues.Count == 1:
                mode = CalendarArithmetic.MidpointToNegativeInfinity;
                break;

            case "Ceiling" when argValues.Count == 1:
                mode = CalendarArithmetic.MidpointToPositiveInfinity;
                break;

            case "Round":
                if (argValues.Count == 1)
                {
                    decimals = 0;
                    mode = CalendarArithmetic.MidpointToEven;
                }
                else if (argValues.Count == 2)
                {
                    var secondParamType = method.Parameters[1].Type;
                    if (secondParamType.SpecialType == SpecialType.System_Int32)
                    {
                        if (!TryGetConstantInt(GetOrderedArgOp(inv, 1), out decimals))
                        {
                            throw new ContractLoweringException("decimal.Round decimals argument must be a compile-time constant integer (0..28).");
                        }
                    }
                    else if (string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(secondParamType.OriginalDefinition), "System.MidpointRounding", StringComparison.Ordinal))
                    {
                        if (!TryGetConstantInt(GetOrderedArgOp(inv, 1), out mode))
                        {
                            throw new ContractLoweringException("decimal.Round MidpointRounding mode must be a compile-time constant.");
                        }
                    }
                    else
                    {
                        return false;
                    }
                }
                else if (argValues.Count == 3)
                {
                    if (!TryGetConstantInt(GetOrderedArgOp(inv, 1), out decimals))
                    {
                        throw new ContractLoweringException("decimal.Round decimals argument must be a compile-time constant integer (0..28).");
                    }
                    if (!TryGetConstantInt(GetOrderedArgOp(inv, 2), out mode))
                    {
                        throw new ContractLoweringException("decimal.Round MidpointRounding mode must be a compile-time constant.");
                    }
                }
                else
                {
                    return false;
                }
                break;

            default:
                return false;
        }

        if (decimals < 0 || decimals > 28)
        {
            throw new ContractLoweringException($"decimal.Round decimals value {decimals} is out of valid range 0..28.");
        }

        if (mode is < CalendarArithmetic.MidpointToEven or > CalendarArithmetic.MidpointToPositiveInfinity)
        {
            throw new ContractLoweringException($"Unsupported MidpointRounding mode ({mode}).");
        }

        var decType = _compilation.GetSpecialType(SpecialType.System_Decimal);
        var x = _translator.ConvertTo(_translator.UnwrapRefinedIfApplicable(argValues[0]), decType);
        var scaleInt = BigInteger.Pow(10, decimals);
        var scaleReal = scaleInt.ToString(CultureInfo.InvariantCulture) + ".0";
        var scaledX = decimals == 0 ? x.Term : $"(* {x.Term} {scaleReal})";

        // A value already a multiple of 10^-d is its own rounding to d places, in every mode (#228). Saying so directly
        // spares Z3 an integer to find: it gave up on `decimal.Round(a - b, 2) == a - b` for two amounts in cents.
        if (TryGetDecimalShape(x.Term, out var knownScale, out _) && knownScale <= decimals)
        {
            result = new SmtTypedTerm(x.Term, decType);
            return true;
        }

        if (_inQuantifierDepth > 0)
        {
            // Pure inline expression inside a quantifier (no top-level declare-const)
            var inlineTerm = BuildInlineRoundingTerm(scaledX, x.Term, scaleReal, decimals, mode);
            result = new SmtTypedTerm(inlineTerm, decType);
            return true;
        }

        var key = $"{x.Term}|{decimals}|{mode}";
        if (!_memoizedRoundTerms.TryGetValue(key, out var roundedTerm))
        {
            var kName = $"rnd_k_{++_ssaCounter}";
            _decls.Add($"(declare-const {kName} Int)");
            var kReal = $"(to_real {kName})";

            switch (mode)
            {
                case CalendarArithmetic.MidpointToEven:
                    AssumeModelled($"(<= (- {kReal} 0.5) {scaledX})", PremiseKind.DecimalRound, "Round lower bound", loc);
                    AssumeModelled($"(<= {scaledX} (+ {kReal} 0.5))", PremiseKind.DecimalRound, "Round upper bound", loc);
                    AssumeModelled(
                        $"(=> (or (= {scaledX} (- {kReal} 0.5)) (= {scaledX} (+ {kReal} 0.5))) (= (mod {kName} 2) 0))",
                        PremiseKind.DecimalRound, "Round ToEven tie-breaker", loc);
                    break;

                case CalendarArithmetic.MidpointAwayFromZero:
                    AssumeModelled($"(<= (- {kReal} 0.5) {scaledX})", PremiseKind.DecimalRound, "Round lower bound", loc);
                    AssumeModelled($"(<= {scaledX} (+ {kReal} 0.5))", PremiseKind.DecimalRound, "Round upper bound", loc);
                    AssumeModelled($"(=> (= {scaledX} (+ {kReal} 0.5)) (< {x.Term} 0.0))", PremiseKind.DecimalRound, "Round AwayFromZero positive tie-breaker", loc);
                    AssumeModelled($"(=> (= {scaledX} (- {kReal} 0.5)) (> {x.Term} 0.0))", PremiseKind.DecimalRound, "Round AwayFromZero negative tie-breaker", loc);
                    break;

                case CalendarArithmetic.MidpointToZero:
                    AssumeModelled($"(=> (>= {x.Term} 0.0) (and (<= {kReal} {scaledX}) (< {scaledX} (to_real (+ {kName} 1)))))", PremiseKind.DecimalRound, "Truncate non-negative", loc);
                    AssumeModelled($"(=> (< {x.Term} 0.0) (and (< (to_real (- {kName} 1)) {scaledX}) (<= {scaledX} {kReal})))", PremiseKind.DecimalRound, "Truncate negative", loc);
                    break;

                case CalendarArithmetic.MidpointToNegativeInfinity:
                    AssumeModelled($"(<= {kReal} {scaledX})", PremiseKind.DecimalRound, "Floor lower bound", loc);
                    AssumeModelled($"(< {scaledX} (to_real (+ {kName} 1)))", PremiseKind.DecimalRound, "Floor upper bound", loc);
                    break;

                case CalendarArithmetic.MidpointToPositiveInfinity:
                    AssumeModelled($"(< (to_real (- {kName} 1)) {scaledX})", PremiseKind.DecimalRound, "Ceiling lower bound", loc);
                    AssumeModelled($"(<= {scaledX} {kReal})", PremiseKind.DecimalRound, "Ceiling upper bound", loc);
                    break;
            }

            roundedTerm = decimals == 0 ? kReal : $"(/ {kReal} {scaleReal})";
            _memoizedRoundTerms[key] = roundedTerm;
            _roundingGrids[roundedTerm] = (x.Term, decimals);
        }

        // Rounding to d places gives a multiple of 10^-d, and never passes an integer bound of x (see TryGetDecimalShape):
        // rounding is monotone and an integer is a multiple of 10^-d. So a rounded value of bounded size has a known
        // shape again, whatever rounded before it (#228).
        if (TryGetDecimalShape(x.Term, out var xScale, out var xBound))
        {
            RecordDecimalShape(roundedTerm, Math.Min(xScale, decimals), xBound);
        }
        else if (TryGetDecimalInterval(x.Term, out var xLo, out var xHi))
        {
            RecordDecimalShape(roundedTerm, decimals, BigInteger.Max(BigInteger.Abs(xLo), BigInteger.Abs(xHi)));
        }
        if (TryGetDecimalInterval(x.Term, out var lo, out var hi))
        {
            RecordDecimalInterval(roundedTerm, lo, hi);
        }

        result = new SmtTypedTerm(roundedTerm, decType);
        return true;
    }

    private static string BuildInlineRoundingTerm(string scaledX, string rawX, string scaleReal, int decimals, int mode)
    {
        var f = $"(to_int {scaledX})";
        var r = $"(- {scaledX} (to_real {f}))";
        var kExpr = mode switch
        {
            CalendarArithmetic.MidpointToEven =>
                $"(ite (< {r} 0.5) {f} (ite (> {r} 0.5) (+ {f} 1) (ite (= (mod {f} 2) 0) {f} (+ {f} 1))))",
            CalendarArithmetic.MidpointAwayFromZero =>
                $"(ite (< {r} 0.5) {f} (ite (> {r} 0.5) (+ {f} 1) (ite (>= {rawX} 0.0) (+ {f} 1) {f})))",
            CalendarArithmetic.MidpointToZero =>
                $"(ite (or (>= {rawX} 0.0) (= {r} 0.0)) {f} (+ {f} 1))",
            CalendarArithmetic.MidpointToNegativeInfinity => f,
            CalendarArithmetic.MidpointToPositiveInfinity =>
                $"(ite (= {r} 0.0) {f} (+ {f} 1))",
            _ => f
        };

        return decimals == 0 ? $"(to_real {kExpr})" : $"(/ (to_real {kExpr}) {scaleReal})";
    }

    private bool TryLowerCalendarStaticMember(ITypeSymbol containingType, string memberName, ITypeSymbol memberType, out SmtTypedTerm result)
    {
        result = default!;
        var kind = CalendarArithmetic.Classify(containingType);
        if (kind == CalendarTypeKind.None) return false;

        switch (kind)
        {
            case CalendarTypeKind.DateOnly:
                if (memberName == "MinValue") { result = new SmtTypedTerm("0", memberType); return true; }
                if (memberName == "MaxValue") { result = new SmtTypedTerm(CalendarArithmetic.DateOnlyMaxDayNumber.ToString(CultureInfo.InvariantCulture), memberType); return true; }
                break;

            case CalendarTypeKind.DateTime:
                if (memberName == "MinValue") { result = new SmtTypedTerm("0", memberType); return true; }
                if (memberName == "MaxValue") { result = new SmtTypedTerm(CalendarArithmetic.DateTimeMaxTicks.ToString(CultureInfo.InvariantCulture), memberType); return true; }
                if (memberName == "UnixEpoch") { result = new SmtTypedTerm(CalendarArithmetic.UnixEpochTicks.ToString(CultureInfo.InvariantCulture), memberType); return true; }
                break;

            case CalendarTypeKind.DateTimeOffset:
                if (memberName == "MinValue") { result = new SmtTypedTerm("(mk-VerDateTimeOffset 0 0)", memberType); return true; }
                if (memberName == "MaxValue") { result = new SmtTypedTerm($"(mk-VerDateTimeOffset {CalendarArithmetic.DateTimeMaxTicks} 0)", memberType); return true; }
                if (memberName == "UnixEpoch") { result = new SmtTypedTerm($"(mk-VerDateTimeOffset {CalendarArithmetic.UnixEpochTicks} 0)", memberType); return true; }
                break;

            case CalendarTypeKind.TimeSpan:
                if (memberName == "Zero") { result = new SmtTypedTerm("0", memberType); return true; }
                if (memberName == "MinValue") { result = new SmtTypedTerm(CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks), memberType); return true; }
                if (memberName == "MaxValue") { result = new SmtTypedTerm(CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMaxTicks), memberType); return true; }
                if (memberName == "TicksPerDay") { result = new SmtTypedTerm(_translator.FormatLongLiteral(CalendarArithmetic.TicksPerDay), memberType); return true; }
                if (memberName == "TicksPerHour") { result = new SmtTypedTerm(_translator.FormatLongLiteral(CalendarArithmetic.TicksPerHour), memberType); return true; }
                if (memberName == "TicksPerMinute") { result = new SmtTypedTerm(_translator.FormatLongLiteral(CalendarArithmetic.TicksPerMinute), memberType); return true; }
                if (memberName == "TicksPerSecond") { result = new SmtTypedTerm(_translator.FormatLongLiteral(CalendarArithmetic.TicksPerSecond), memberType); return true; }
                if (memberName == "TicksPerMillisecond") { result = new SmtTypedTerm(_translator.FormatLongLiteral(CalendarArithmetic.TicksPerMillisecond), memberType); return true; }
                break;

            case CalendarTypeKind.TimeOnly:
                if (memberName == "MinValue") { result = new SmtTypedTerm("0", memberType); return true; }
                if (memberName == "MaxValue") { result = new SmtTypedTerm(CalendarArithmetic.TimeOnlyMaxTicks.ToString(CultureInfo.InvariantCulture), memberType); return true; }
                break;
        }

        return false;
    }

    private bool TryLowerCalendarObjectCreation(
        IObjectCreationOperation objCreate,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        var targetType = objCreate.Type;
        var kind = CalendarArithmetic.Classify(targetType);
        if (kind == CalendarTypeKind.None) return false;

        var loc = objCreate.Syntax.GetLocation();
        string IntArgument(int ordinal) =>
            _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, ordinal).Value, gamma, env, emitObligations, inlineDepth));
        bool AllIntParameters(int count) =>
            objCreate.Arguments.Length == count && objCreate.Arguments.All(a => a.Parameter?.Type.SpecialType == SpecialType.System_Int32);

        switch (kind)
        {
            case CalendarTypeKind.DateOnly:
                if (objCreate.Arguments.Length == 0)
                {
                    result = new SmtTypedTerm("0", targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 3 &&
                    TryGetConstantInt(ArgumentFor(objCreate.Arguments, 0).Value, out var y) &&
                    TryGetConstantInt(ArgumentFor(objCreate.Arguments, 1).Value, out var m) &&
                    TryGetConstantInt(ArgumentFor(objCreate.Arguments, 2).Value, out var d) &&
                    CalendarArithmetic.TryComputeDayNumber(y, m, d, out var dayNum))
                {
                    result = new SmtTypedTerm(dayNum.ToString(CultureInfo.InvariantCulture), targetType!);
                    return true;
                }
                if (AllIntParameters(3))
                {
                    // new DateOnly(year, month, day) with values only known at run time: each must be in range (ArgumentOutOfRangeException).
                    result = new SmtTypedTerm(LowerDateArguments(IntArgument(0), IntArgument(1), IntArgument(2), "DateOnly", objCreate.Syntax, loc, gamma), targetType!);
                    return true;
                }
                throw new ContractLoweringException($"Unsupported DateOnly constructor '{objCreate.Syntax}'.");

            case CalendarTypeKind.TimeOnly:
                if (objCreate.Arguments.Length == 0)
                {
                    result = new SmtTypedTerm("0", targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 1 && ArgumentFor(objCreate.Arguments, 0).Parameter?.Type.SpecialType == SpecialType.System_Int64)
                {
                    var ticks = IntArgument(0);
                    EmitTimeOnlyRangeObligation(ticks, $"TimeOnly ticks out of range (0 to TimeOnly.MaxValue.Ticks) in '{objCreate.Syntax}'", loc, gamma);
                    result = new SmtTypedTerm(ticks, targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length is >= 2 and <= 5 && AllIntParameters(objCreate.Arguments.Length))
                {
                    var parts = Enumerable.Range(0, objCreate.Arguments.Length).Select(IntArgument).ToArray();
                    result = new SmtTypedTerm(LowerTimeArguments(parts, "TimeOnly", objCreate.Syntax, loc, gamma), targetType!);
                    return true;
                }
                throw new ContractLoweringException($"Unsupported TimeOnly constructor '{objCreate.Syntax}'.");

            case CalendarTypeKind.DateTime:
                if (objCreate.Arguments.Length == 0)
                {
                    result = new SmtTypedTerm("0", targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 1 && ArgumentFor(objCreate.Arguments, 0).Parameter?.Type.SpecialType == SpecialType.System_Int64)
                {
                    var ticks = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 0).Value, gamma, env, emitObligations, inlineDepth));
                    EmitDateTimeRangeObligation(ticks, $"DateTime ticks out of range in '{objCreate.Syntax}'", loc, gamma);
                    result = new SmtTypedTerm(ticks, targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length is 3 or 6 or 7 && AllIntParameters(objCreate.Arguments.Length))
                {
                    // new DateTime(year, month, day[, hour, minute, second[, millisecond]]): constants fold, other values get
                    // the range obligations of each part (ArgumentOutOfRangeException). A second of 60 is refused too: .NET
                    // accepts it only on a Windows machine with leap seconds turned on, so the model requires 0..59.
                    var args = Enumerable.Range(0, objCreate.Arguments.Length).Select(IntArgument).ToArray();
                    var dayNumber = LowerDateArguments(args[0], args[1], args[2], "DateTime", objCreate.Syntax, loc, gamma);
                    var timeOfDay = args.Length == 3 ? "0" : LowerTimeArguments(args.Skip(3).ToArray(), "DateTime", objCreate.Syntax, loc, gamma);
                    result = new SmtTypedTerm(TicksOf(dayNumber, timeOfDay), targetType!);
                    return true;
                }
                throw new ContractLoweringException($"Unsupported DateTime constructor '{objCreate.Syntax}'.");

            case CalendarTypeKind.TimeSpan:
                if (objCreate.Arguments.Length == 0)
                {
                    result = new SmtTypedTerm("0", targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 1 && ArgumentFor(objCreate.Arguments, 0).Parameter?.Type.SpecialType == SpecialType.System_Int64)
                {
                    var ticks = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 0).Value, gamma, env, emitObligations, inlineDepth));
                    EmitTimeSpanRangeObligation(ticks, $"TimeSpan ticks out of range in '{objCreate.Syntax}'", loc, gamma);
                    result = new SmtTypedTerm(ticks, targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 3)
                {
                    var tsH = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 0).Value, gamma, env, emitObligations, inlineDepth));
                    var tsM = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 1).Value, gamma, env, emitObligations, inlineDepth));
                    var tsS = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 2).Value, gamma, env, emitObligations, inlineDepth));
                    var sum = $"(+ (* {tsH} {CalendarArithmetic.TicksPerHour}) (* {tsM} {CalendarArithmetic.TicksPerMinute}) (* {tsS} {CalendarArithmetic.TicksPerSecond}))";
                    EmitTimeSpanRangeObligation(sum, $"TimeSpan overflow in '{objCreate.Syntax}'", loc, gamma);
                    result = new SmtTypedTerm(sum, targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 4)
                {
                    var tsD = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 0).Value, gamma, env, emitObligations, inlineDepth));
                    var tsH = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 1).Value, gamma, env, emitObligations, inlineDepth));
                    var tsM = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 2).Value, gamma, env, emitObligations, inlineDepth));
                    var tsS = _translator.IntTermForIndex(LowerExpression(ArgumentFor(objCreate.Arguments, 3).Value, gamma, env, emitObligations, inlineDepth));
                    var sum = $"(+ (* {tsD} {CalendarArithmetic.TicksPerDay}) (* {tsH} {CalendarArithmetic.TicksPerHour}) (* {tsM} {CalendarArithmetic.TicksPerMinute}) (* {tsS} {CalendarArithmetic.TicksPerSecond}))";
                    EmitTimeSpanRangeObligation(sum, $"TimeSpan overflow in '{objCreate.Syntax}'", loc, gamma);
                    result = new SmtTypedTerm(sum, targetType!);
                    return true;
                }
                throw new ContractLoweringException($"Unsupported TimeSpan constructor '{objCreate.Syntax}'.");

            case CalendarTypeKind.DateTimeOffset:
                if (objCreate.Arguments.Length == 0)
                {
                    result = new SmtTypedTerm("(mk-VerDateTimeOffset 0 0)", targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 2 &&
                    ArgumentFor(objCreate.Arguments, 0).Parameter?.Type.SpecialType == SpecialType.System_Int64 &&
                    CalendarArithmetic.Classify(ArgumentFor(objCreate.Arguments, 1).Parameter?.Type) == CalendarTypeKind.TimeSpan)
                {
                    // new DateTimeOffset(ticks, offset): ticks is the clock time.
                    var clock = IntArgument(0);
                    var offset = LowerExpression(ArgumentFor(objCreate.Arguments, 1).Value, gamma, env, emitObligations, inlineDepth).Term;
                    EmitDateTimeRangeObligation(clock, $"DateTimeOffset clock ticks out of range in '{objCreate.Syntax}'", loc, gamma);
                    result = new SmtTypedTerm(LowerOffsetDateTime(clock, offset, "DateTimeOffset", objCreate.Syntax, loc, gamma), targetType!);
                    return true;
                }
                if (objCreate.Arguments.Length == 7 &&
                    objCreate.Arguments.Take(6).All(a => a.Parameter?.Type.SpecialType == SpecialType.System_Int32) &&
                    CalendarArithmetic.Classify(ArgumentFor(objCreate.Arguments, 6).Parameter?.Type) == CalendarTypeKind.TimeSpan)
                {
                    // new DateTimeOffset(year, month, day, hour, minute, second, offset): the clock time is the DateTime of
                    // the six parts (with its obligations); the offset and the UTC time are checked as for (ticks, offset).
                    var args = Enumerable.Range(0, 6).Select(IntArgument).ToArray();
                    var dayNumber = LowerDateArguments(args[0], args[1], args[2], "DateTimeOffset", objCreate.Syntax, loc, gamma);
                    var timeOfDay = LowerTimeArguments(args.Skip(3).ToArray(), "DateTimeOffset", objCreate.Syntax, loc, gamma);
                    var offset = LowerExpression(ArgumentFor(objCreate.Arguments, 6).Value, gamma, env, emitObligations, inlineDepth).Term;
                    var clock = TicksOf(dayNumber, timeOfDay);
                    result = new SmtTypedTerm(LowerOffsetDateTime(clock, offset, "DateTimeOffset", objCreate.Syntax, loc, gamma), targetType!);
                    return true;
                }
                throw new ContractLoweringException($"Unsupported DateTimeOffset constructor '{objCreate.Syntax}'.");
        }

        return false;
    }

    /// <summary>True for a non-nullable value type or <c>string</c> that is not <paramref name="calendarType"/>: a boxed one is never equal to it.</summary>
    private static bool IsKnownOtherNonNullType(ITypeSymbol? type, ITypeSymbol calendarType) =>
        type is not null &&
        !SymbolEqualityComparer.Default.Equals(type, calendarType) &&
        type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T &&
        (type.IsValueType || type.SpecialType == SpecialType.System_String);

    /// <summary>True when every argument after the first was left out by the caller (an optional parameter, always 0 for the calendar overloads).</summary>
    private static bool OnlyFirstArgumentGiven(IInvocationOperation inv) =>
        inv.Arguments.Length >= 1 && inv.Arguments.Skip(1).All(a => a.ArgumentKind == ArgumentKind.DefaultValue);

    /// <summary>
    /// Lowers a call on a calendar type: <c>Equals</c> and <c>CompareTo</c> first, then the members of the receiver's type, each
    /// in its own method (which returns null for a member the model does not cover). A framework member the manifest lists but
    /// no method covers in that shape is refused, never left unconstrained.
    /// </summary>
    private bool TryLowerCalendarInvocation(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth,
        out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        var kind = CalendarArithmetic.Classify(method.ContainingType);
        if (kind == CalendarTypeKind.None) return false;

        var loc = inv.Syntax.GetLocation();

        if (TryLowerCalendarComparison(inv, recvTerm, argValues, kind, out result))
        {
            return true;
        }

        var lowered = kind switch
        {
            CalendarTypeKind.DateOnly => TryLowerDateOnlyInvocation(inv, recvTerm, argValues, gamma),
            CalendarTypeKind.TimeOnly => TryLowerTimeOnlyInvocation(inv, recvTerm, argValues, gamma, env, emitObligations, inlineDepth, loc, out var timeOnly) ? timeOnly : null,
            CalendarTypeKind.DateTime => TryLowerDateTimeInvocation(inv, recvTerm, argValues, gamma, env, emitObligations, inlineDepth),
            CalendarTypeKind.DateTimeOffset => TryLowerDateTimeOffsetInvocation(inv, recvTerm, argValues, gamma, env, emitObligations, inlineDepth),
            CalendarTypeKind.TimeSpan => TryLowerTimeSpanInvocation(inv, recvTerm, argValues, gamma, env, emitObligations, inlineDepth),
            _ => null
        };
        if (lowered is not null)
        {
            result = lowered;
            return true;
        }

        if (CalendarArithmetic.IsTrustedCalendarMethod(method))
        {
            // A method the analyzer trusts by name, but not in this shape (another overload, extra arguments): never leave its result unconstrained.
            throw new ContractLoweringException($"Unsupported overload '{method.ToDisplayString()}'; the calendar model covers the single-argument forms.");
        }

        return false;
    }

    /// <summary><c>Equals</c> and <c>CompareTo</c> of a calendar type, for the strongly typed overload and for the object overload given a boxed value of the same type or <see langword="null"/>.</summary>
    private bool TryLowerCalendarComparison(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        CalendarTypeKind kind,
        out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        if (method.Name is not ("Equals" or "CompareTo") || recvTerm is null || argValues.Count != 1)
        {
            return false;
        }

        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var other = argValues[0];
        if (method.Parameters[0].Type.SpecialType == SpecialType.System_Object)
        {
            if (TryLowerBoxedCalendarComparison(inv, out result))
            {
                return true;
            }
        }
        else if (!SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, method.ContainingType))
        {
            throw new ContractLoweringException($"Unsupported overload '{method.ToDisplayString()}'.");
        }

        if (method.Name == "Equals")
        {
            result = kind == CalendarTypeKind.DateTimeOffset
                ? new SmtTypedTerm($"(= (dto_utc_ticks {recvTerm.Term}) (dto_utc_ticks {other.Term}))", boolType)
                : new SmtTypedTerm($"(= {recvTerm.Term} {other.Term})", boolType);
            return true;
        }

        var l = kind == CalendarTypeKind.DateTimeOffset ? $"(dto_utc_ticks {recvTerm.Term})" : recvTerm.Term;
        var r = kind == CalendarTypeKind.DateTimeOffset ? $"(dto_utc_ticks {other.Term})" : other.Term;
        var cmp = $"(ite (< {l} {r}) (- 1) (ite (> {l} {r}) 1 0))";
        result = _translator.ConvertTo(new SmtTypedTerm(cmp, intType), intType);
        return true;
    }

    /// <summary>
    /// <c>Equals(object)</c> or <c>CompareTo(object)</c> of a calendar type given a boxed value: true with the verdict in
    /// <paramref name="result"/> for <see langword="null"/> or (for <c>Equals</c>) a value of another type, false for a value of the same type (the
    /// caller lowers it as the typed overload), and a refusal for anything else.
    /// </summary>
    private bool TryLowerBoxedCalendarComparison(IInvocationOperation inv, out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        // Equals(object) / CompareTo(object): the argument is a boxed value, so only its static type tells what it is.
        var inner = GetOrderedArgOp(inv, 0);
        while (inner is IConversionOperation boxing && boxing.Type?.SpecialType == SpecialType.System_Object)
        {
            inner = boxing.Operand;
        }

        if (SymbolEqualityComparer.Default.Equals(inner.Type, method.ContainingType))
        {
            // the same type: exactly the strongly typed overload, which the caller goes on to lower
            return false;
        }

        if (inner.ConstantValue.HasValue && inner.ConstantValue.Value is null)
        {
            // null: never equal, and sorts before everything (CompareTo returns 1).
            result = method.Name == "Equals"
                ? new SmtTypedTerm("false", boolType)
                : _translator.ConvertTo(new SmtTypedTerm("1", intType), intType);
            return true;
        }

        if (method.Name == "Equals" && IsKnownOtherNonNullType(inner.Type, method.ContainingType))
        {
            result = new SmtTypedTerm("false", boolType); // a boxed value of another type is never equal
            return true;
        }

        throw new ContractLoweringException(
            $"'{method.ContainingType.Name}.{method.Name}(object)' is only modeled for an argument of type {method.ContainingType.Name} or null (CompareTo throws for another type); pass a {method.ContainingType.Name} to use the typed overload.");
    }

    /// <summary>The members of <c>DateOnly</c>, held as its day number: <c>FromDayNumber</c>, <c>AddDays</c>, <c>AddMonths</c>, <c>AddYears</c>, <c>FromDateTime</c> and <c>ToDateTime</c>.</summary>
    private SmtTypedTerm? TryLowerDateOnlyInvocation(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        if (method.Name == "FromDayNumber" && argValues.Count == 1)
        {
            var dn = _translator.IntTermForIndex(argValues[0]);
            EmitDateOnlyRangeObligation(dn, $"DateOnly.FromDayNumber out of range in '{inv.Syntax}'", loc, gamma);
            return new SmtTypedTerm(dn, method.ReturnType);
        }
        if (method.Name == "AddDays" && recvTerm is not null && argValues.Count == 1)
        {
            var delta = _translator.IntTermForIndex(argValues[0]);
            var next = $"(+ {recvTerm.Term} {delta})";
            EmitDateOnlyRangeObligation(next, $"DateOnly.AddDays out of valid calendar range in '{inv.Syntax}'", loc, gamma);
            return new SmtTypedTerm(next, method.ReturnType);
        }
        if (method.Name is "AddMonths" or "AddYears" && recvTerm is not null && argValues.Count == 1 && IsInt32Parameter(method, 0))
        {
            return new SmtTypedTerm(LowerAddMonthsOrYears(recvTerm.Term, _translator.IntTermForIndex(argValues[0]), method.Name, "DateOnly", inv.Syntax, loc, gamma), method.ReturnType);
        }
        if (method.Name == "FromDateTime" && method.IsStatic && argValues.Count == 1 && CalendarArithmetic.Classify(method.Parameters[0].Type) == CalendarTypeKind.DateTime)
        {
            return new SmtTypedTerm(DayOfTicks(argValues[0].Term), method.ReturnType);
        }
        if (method.Name == "ToDateTime" && recvTerm is not null && argValues.Count == 1 && CalendarArithmetic.Classify(method.Parameters[0].Type) == CalendarTypeKind.TimeOnly)
        {
            // The DateTime is of kind Unspecified; the model of DateTime has no kind, and nothing it models reads one.
            return new SmtTypedTerm(TicksOf(recvTerm.Term, argValues[0].Term), method.ReturnType);
        }

        return null;
    }

    /// <summary>The members of <c>DateTime</c>, held as its ticks: <c>AddMonths</c>, <c>AddYears</c>, <c>IsLeapYear</c>, <c>DaysInMonth</c>, and the tick arithmetic.</summary>
    private SmtTypedTerm? TryLowerDateTimeInvocation(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        var intType = _compilation.GetSpecialType(SpecialType.System_Int32);
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        if (method.Name is "AddMonths" or "AddYears" && recvTerm is not null && argValues.Count == 1 && IsInt32Parameter(method, 0))
        {
            var day = DayOfTicks(recvTerm.Term);
            var newDay = LowerAddMonthsOrYears(day, _translator.IntTermForIndex(argValues[0]), method.Name, "DateTime", inv.Syntax, loc, gamma);
            return new SmtTypedTerm(TicksOf(newDay, TimeOfDayOfTicks(recvTerm.Term)), method.ReturnType);
        }
        if (method.IsStatic && method.Name == "IsLeapYear" && argValues.Count == 1 && IsInt32Parameter(method, 0))
        {
            var year = _translator.IntTermForIndex(argValues[0]);
            _types.EnsureGregorianFunctions();
            EmitSafetyObligation("Precondition", $"DateTime.IsLeapYear year must be 1..9999 in '{inv.Syntax}'", loc, gamma, $"(and (<= 1 {year}) (<= {year} 9999))");
            return new SmtTypedTerm($"(ver-cal-leap {year})", boolType);
        }
        if (method.IsStatic && method.Name == "DaysInMonth" && argValues.Count == 2 && IsInt32Parameter(method, 0) && IsInt32Parameter(method, 1))
        {
            var year = _translator.IntTermForIndex(argValues[0]);
            var month = _translator.IntTermForIndex(argValues[1]);
            _types.EnsureGregorianFunctions();
            EmitSafetyObligation("Precondition", $"DateTime.DaysInMonth month must be 1..12 in '{inv.Syntax}'", loc, gamma, $"(and (<= 1 {month}) (<= {month} 12))");
            EmitSafetyObligation("Precondition", $"DateTime.DaysInMonth year must be 1..9999 in '{inv.Syntax}'", loc, gamma, $"(and (<= 1 {year}) (<= {year} 9999))");
            return _translator.ConvertTo(new SmtTypedTerm($"(ver-cal-days-in-month {year} {month})", intType), intType);
        }
        if (recvTerm is not null && argValues.Count == 1)
        {
            return TryLowerDateTimeTickArithmetic(inv, recvTerm, argValues, gamma, env, emitObligations, inlineDepth);
        }

        return null;
    }

    /// <summary><c>AddDays</c>...<c>AddMilliseconds</c>, <c>AddTicks</c>, <c>Add(TimeSpan)</c> and <c>Subtract</c> of a <c>DateTime</c>, and the difference of two of them.</summary>
    private SmtTypedTerm? TryLowerDateTimeTickArithmetic(
        IInvocationOperation inv,
        SmtTypedTerm recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        string? deltaTicks = TryTickDelta(inv, method, argValues, gamma, env, emitObligations, inlineDepth);

        if (deltaTicks is not null)
        {
            var next = $"(+ {recvTerm.Term} {deltaTicks})";
            EmitDateTimeRangeObligation(next, $"DateTime.{method.Name} out of valid calendar range in '{inv.Syntax}'", loc, gamma);
            return new SmtTypedTerm(next, method.ReturnType);
        }

        if (method.Name == "Subtract" && CalendarArithmetic.Classify(argValues[0].Type) == CalendarTypeKind.DateTime)
        {
            return new SmtTypedTerm($"(- {recvTerm.Term} {argValues[0].Term})", method.ReturnType);
        }

        return null;
    }

    /// <summary>The members of <c>DateTimeOffset</c>, held as its UTC ticks and its offset: <c>FromUnixTime*</c>, <c>AddMonths</c>, <c>AddYears</c> and <c>ToOffset</c>, then the instance members.</summary>
    private SmtTypedTerm? TryLowerDateTimeOffsetInvocation(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        if (method.IsStatic && method.Name is "FromUnixTimeSeconds" or "FromUnixTimeMilliseconds" && argValues.Count == 1 &&
            method.Parameters[0].Type.SpecialType == SpecialType.System_Int64)
        {
            var seconds = method.Name == "FromUnixTimeSeconds";
            var count = _translator.IntTermForIndex(argValues[0]);
            var (min, max) = seconds
                ? (CalendarArithmetic.UnixSecondsMin, CalendarArithmetic.UnixSecondsMax)
                : (CalendarArithmetic.UnixMillisecondsMin, CalendarArithmetic.UnixMillisecondsMax);
            EmitSafetyObligation("Overflow", $"DateTimeOffset.{method.Name} argument out of range in '{inv.Syntax}'", loc, gamma,
                $"(and (>= {count} {CalendarArithmetic.FormatLongInt(min)}) (<= {count} {max}))");
            var unit = seconds ? CalendarArithmetic.TicksPerSecond : CalendarArithmetic.TicksPerMillisecond;
            return new SmtTypedTerm($"(mk-VerDateTimeOffset (+ (* {count} {unit}) {CalendarArithmetic.UnixEpochTicks}) 0)", method.ReturnType);
        }
        if (recvTerm is not null && method.Name is "AddMonths" or "AddYears" && argValues.Count == 1 && IsInt32Parameter(method, 0))
        {
            // The clock time gets the months or years (as DateTime.AddMonths), then the UTC time must stay in range.
            var off = $"(dto_offset_ticks {recvTerm.Term})";
            var clock = _knownClock.TryGetValue(recvTerm.Term, out var knownClock) ? knownClock : $"(+ (dto_utc_ticks {recvTerm.Term}) {off})";
            var day = DayOfTicks(clock);
            var newDay = LowerAddMonthsOrYears(day, _translator.IntTermForIndex(argValues[0]), method.Name, "DateTimeOffset", inv.Syntax, loc, gamma);
            var newClock = TicksOf(newDay, TimeOfDayOfTicks(clock));
            var newUtc = $"(- {newClock} {off})";
            EmitDateTimeRangeObligation(newUtc, $"DateTimeOffset.{method.Name} UTC time out of range in '{inv.Syntax}'", loc, gamma);
            return new SmtTypedTerm(RecordClock($"(mk-VerDateTimeOffset {newUtc} {off})", newClock), method.ReturnType);
        }
        if (recvTerm is not null && method.Name == "ToOffset" && argValues.Count == 1 && CalendarArithmetic.Classify(method.Parameters[0].Type) == CalendarTypeKind.TimeSpan)
        {
            // new DateTimeOffset((UtcDateTime + offset).Ticks, offset): the clock time must be a DateTime, and the offset valid.
            var utc = $"(dto_utc_ticks {recvTerm.Term})";
            var offset = argValues[0].Term;
            EmitDateTimeRangeObligation($"(+ {utc} {offset})", $"DateTimeOffset.ToOffset clock time out of range in '{inv.Syntax}'", loc, gamma);
            EmitOffsetObligations(offset, "DateTimeOffset.ToOffset", inv.Syntax, loc, gamma);
            return new SmtTypedTerm($"(mk-VerDateTimeOffset {utc} {offset})", method.ReturnType);
        }
        if (recvTerm is not null)
        {
            return TryLowerDateTimeOffsetInstanceInvocation(inv, recvTerm, argValues, gamma, env, emitObligations, inlineDepth);
        }

        return null;
    }

    /// <summary><c>ToUnixTimeSeconds</c>, <c>ToUnixTimeMilliseconds</c>, the tick arithmetic and <c>Subtract</c> of a <c>DateTimeOffset</c>.</summary>
    private SmtTypedTerm? TryLowerDateTimeOffsetInstanceInvocation(
        IInvocationOperation inv,
        SmtTypedTerm recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        var longType = _compilation.GetSpecialType(SpecialType.System_Int64);
        if (method.Name == "ToUnixTimeSeconds" && argValues.Count == 0)
        {
            var secs = $"(- (div (dto_utc_ticks {recvTerm.Term}) {CalendarArithmetic.TicksPerSecond}) {CalendarArithmetic.UnixEpochSeconds})";
            return _translator.ConvertTo(new SmtTypedTerm(secs, longType), longType);
        }
        if (method.Name == "ToUnixTimeMilliseconds" && argValues.Count == 0)
        {
            var ms = $"(- (div (dto_utc_ticks {recvTerm.Term}) {CalendarArithmetic.TicksPerMillisecond}) {CalendarArithmetic.UnixEpochMilliseconds})";
            return _translator.ConvertTo(new SmtTypedTerm(ms, longType), longType);
        }
        if (argValues.Count == 1)
        {
            string? deltaTicks = TryTickDelta(inv, method, argValues, gamma, env, emitObligations, inlineDepth);

            if (deltaTicks is not null)
            {
                var newUtc = $"(+ (dto_utc_ticks {recvTerm.Term}) {deltaTicks})";
                var off = $"(dto_offset_ticks {recvTerm.Term})";
                EmitDateTimeRangeObligation(newUtc, $"DateTimeOffset.{method.Name} UTC ticks out of range in '{inv.Syntax}'", loc, gamma);
                EmitDateTimeRangeObligation($"(+ {newUtc} {off})", $"DateTimeOffset.{method.Name} local ticks out of range in '{inv.Syntax}'", loc, gamma);
                return new SmtTypedTerm($"(mk-VerDateTimeOffset {newUtc} {off})", method.ReturnType);
            }

            if (method.Name == "Subtract" && CalendarArithmetic.Classify(argValues[0].Type) == CalendarTypeKind.DateTimeOffset)
            {
                return new SmtTypedTerm($"(- (dto_utc_ticks {recvTerm.Term}) (dto_utc_ticks {argValues[0].Term}))", method.ReturnType);
            }
        }

        return null;
    }

    /// <summary>The members of <c>TimeSpan</c>, held as its ticks: the <c>From*</c> factories, then the instance members.</summary>
    private SmtTypedTerm? TryLowerTimeSpanInvocation(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        if (method.IsStatic && OnlyFirstArgumentGiven(inv))
        {
            string? ticksTerm = method.Name switch
            {
                "FromTicks" => _translator.IntTermForIndex(argValues[0]),
                "FromMicroseconds" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerMicrosecond, TimeSpanFrom, gamma, env, emitObligations, inlineDepth),
                "FromDays" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerDay, TimeSpanFrom, gamma, env, emitObligations, inlineDepth),
                "FromHours" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerHour, TimeSpanFrom, gamma, env, emitObligations, inlineDepth),
                "FromMinutes" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerMinute, TimeSpanFrom, gamma, env, emitObligations, inlineDepth),
                "FromSeconds" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerSecond, TimeSpanFrom, gamma, env, emitObligations, inlineDepth),
                "FromMilliseconds" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerMillisecond, TimeSpanFrom, gamma, env, emitObligations, inlineDepth),
                _ => null
            };

            if (ticksTerm is not null)
            {
                EmitTimeSpanRangeObligation(ticksTerm, $"TimeSpan.{method.Name} overflow in '{inv.Syntax}'", loc, gamma);
                return new SmtTypedTerm(ticksTerm, method.ReturnType);
            }
        }

        if (method.IsStatic && method.Name is "FromDays" or "FromHours" or "FromMinutes" or "FromSeconds" or "FromMilliseconds" &&
            method.Parameters.Length >= 2 && method.Parameters.All(p => p.Type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64))
        {
            return LowerMultiPartTimeSpan(inv, method, argValues, loc, gamma);
        }

        if (recvTerm is not null)
        {
            return TryLowerTimeSpanInstanceInvocation(inv, recvTerm, argValues, gamma);
        }

        return null;
    }

    /// <summary><c>Multiply</c>, <c>Divide</c>, <c>Add</c>, <c>Subtract</c>, <c>Negate</c> and <c>Duration</c> of a <c>TimeSpan</c>.</summary>
    private SmtTypedTerm? TryLowerTimeSpanInstanceInvocation(
        IInvocationOperation inv,
        SmtTypedTerm recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma)
    {
        var method = inv.TargetMethod;
        var loc = inv.Syntax.GetLocation();
        if (method.Name is "Multiply" or "Divide" && argValues.Count == 1 && IsDoubleTerm(argValues[0]))
        {
            return LowerTimeSpanScale(recvTerm.Term, argValues[0].Term, method.Name == "Divide", method.ReturnType, gamma, loc);
        }
        if (method.Name == "Divide" && argValues.Count == 1 && CalendarArithmetic.Classify(argValues[0].Type) == CalendarTypeKind.TimeSpan)
        {
            return LowerTimeSpanQuotient(recvTerm.Term, argValues[0].Term, method.ReturnType);
        }
        if (method.Name == "Add" && argValues.Count == 1)
        {
            var sum = $"(+ {recvTerm.Term} {argValues[0].Term})";
            EmitTimeSpanRangeObligation(sum, $"TimeSpan.Add overflow in '{inv.Syntax}'", loc, gamma);
            return new SmtTypedTerm(sum, method.ReturnType);
        }
        if (method.Name == "Subtract" && argValues.Count == 1)
        {
            var diff = $"(- {recvTerm.Term} {argValues[0].Term})";
            EmitTimeSpanRangeObligation(diff, $"TimeSpan.Subtract overflow in '{inv.Syntax}'", loc, gamma);
            return new SmtTypedTerm(diff, method.ReturnType);
        }
        if (method.Name == "Negate" && argValues.Count == 0)
        {
            EmitSafetyObligation("Overflow", $"TimeSpan.Negate overflow on TimeSpan.MinValue in '{inv.Syntax}'", loc, gamma,
                $"(not (= {recvTerm.Term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks)}))");
            return new SmtTypedTerm($"(- {recvTerm.Term})", method.ReturnType);
        }
        if (method.Name == "Duration" && argValues.Count == 0)
        {
            EmitSafetyObligation("Overflow", $"TimeSpan.Duration overflow on TimeSpan.MinValue in '{inv.Syntax}'", loc, gamma,
                $"(not (= {recvTerm.Term} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks)}))");
            return new SmtTypedTerm($"(ite (< {recvTerm.Term} 0) (- {recvTerm.Term}) {recvTerm.Term})", method.ReturnType);
        }

        return null;
    }

    /// <summary>
    /// The tick count of the delta that <c>AddDays</c>...<c>AddMilliseconds</c>, <c>AddTicks</c>, <c>Add(TimeSpan)</c> or
    /// <c>Subtract(TimeSpan)</c> adds to a <c>DateTime</c> or a <c>DateTimeOffset</c>, or null when the method is none of these.
    /// The caller has checked that there is one argument.
    /// </summary>
    private string? TryTickDelta(
        IInvocationOperation inv,
        IMethodSymbol method,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        return method.Name switch
        {
            "AddDays" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerDay, DateTimeAdd, gamma, env, emitObligations, inlineDepth),
            "AddHours" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerHour, DateTimeAdd, gamma, env, emitObligations, inlineDepth),
            "AddMinutes" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerMinute, DateTimeAdd, gamma, env, emitObligations, inlineDepth),
            "AddSeconds" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerSecond, DateTimeAdd, gamma, env, emitObligations, inlineDepth),
            "AddMilliseconds" => LowerExactTickDelta(GetOrderedArgOp(inv, 0), CalendarArithmetic.TicksPerMillisecond, DateTimeAdd, gamma, env, emitObligations, inlineDepth),
            "AddTicks" => _translator.IntTermForIndex(argValues[0]),
            "Add" when CalendarArithmetic.Classify(argValues[0].Type) == CalendarTypeKind.TimeSpan => argValues[0].Term,
            "Subtract" when CalendarArithmetic.Classify(argValues[0].Type) == CalendarTypeKind.TimeSpan => $"(- {argValues[0].Term})",
            _ => null
        };
    }

    private static bool IsInt32Parameter(IMethodSymbol method, int ordinal) =>
        method.Parameters.Length > ordinal && method.Parameters[ordinal].Type.SpecialType == SpecialType.System_Int32;

    /// <summary>
    /// <c>AddMonths(k)</c> or <c>AddYears(k)</c> of the day number <paramref name="day"/> (DateOnly, or the date of a DateTime or a
    /// DateTimeOffset's clock time): the new day number, with the obligation that the new year is 1..9999 (ArgumentOutOfRangeException;
    /// it also covers .NET's first check, |months| &lt;= 120000 and |years| &lt;= 10000, which cannot pass the year check anyway).
    /// The day is clamped to the length of the new month: January 31 plus one month is February 28 or 29.
    /// </summary>
    private string LowerAddMonthsOrYears(string day, string count, string methodName, string typeName, SyntaxNode syntax, Location loc, string gamma)
    {
        _types.EnsureGregorianFunctions();
        if (!DecomposeDayNumber(day))
        {
            // Inside a quantifier: the macros, exact but hard for the solver.
            var macroYear = methodName == "AddMonths" ? $"(ver-cal-add-months-year {day} {count})" : $"(+ (ver-cal-year {day}) {count})";
            EmitSafetyObligation("Overflow", $"{typeName}.{methodName} result year out of range (1..9999) in '{syntax}'", loc, gamma,
                $"(and (<= 1 {macroYear}) (<= {macroYear} 9999))");
            return methodName == "AddMonths" ? $"(ver-cal-add-months {day} {count})" : $"(ver-cal-add-years {day} {count})";
        }

        string newYear, newMonth;
        if (methodName == "AddMonths")
        {
            var index = $"(+ (* 12 (ver-cal-y {day})) (- (ver-cal-m {day}) 1) {count})";
            newYear = $"(div {index} 12)";
            newMonth = $"(+ (mod {index} 12) 1)";
        }
        else
        {
            newYear = $"(+ (ver-cal-y {day}) {count})";
            newMonth = $"(ver-cal-m {day})";
        }

        EmitSafetyObligation("Overflow", $"{typeName}.{methodName} result year out of range (1..9999) in '{syntax}'", loc, gamma,
            $"(and (<= 1 {newYear}) (<= {newYear} 9999))");
        var length = $"(ver-cal-days-in-month {newYear} {newMonth})";
        var newDay = $"(ite (< {length} (ver-cal-d {day})) {length} (ver-cal-d {day}))";
        var result = $"(ver-cal-day-number {newYear} {newMonth} {newDay})";
        StateDateParts(result, newYear, newMonth, newDay, $"(and (<= 1 {newYear}) (<= {newYear} 9999))");
        return result;
    }

    /// <summary>
    /// Ties <c>ver-cal-y</c>, <c>ver-cal-m</c> and <c>ver-cal-d</c> to the day number <paramref name="n"/> (an assertion, once per
    /// term; see <see cref="CalendarArithmetic.DateDecompositionAxiom"/>). False inside a quantifier or for a term with a bound
    /// name, where no assertion can mention it: the caller uses the macros then.
    /// </summary>
    private bool DecomposeDayNumber(string n)
    {
        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(n))
        {
            return false;
        }

        _types.EnsureGregorianFunctions();
        if (_statedFacts.Add("ver-cal-parts " + n))
        {
            AssumeDomain(CalendarArithmetic.DateDecompositionAxiom(n), PremiseKind.CalendarAxiom, "Gregorian date of a day number", Location.None);
        }

        return true;
    }

    /// <summary>
    /// The day and time of day each tick-count term was built from (<see cref="TicksOf"/>), and the clock time of each DateTimeOffset
    /// term built from one (<see cref="LowerOffsetDateTime"/>): a read of its parts uses them directly, so the solver need not split
    /// the ticks again. Only terms with no bound name are recorded; a term means the same value wherever it appears.
    /// </summary>
    private readonly Dictionary<string, (string Day, string TimeOfDay)> _knownTicksSplit = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _knownClock = new(StringComparer.Ordinal);

    /// <summary>The day number of a non-negative tick count: the day it was built from, else <c>ver-ticks-day</c> where it can be tied, else division.</summary>
    private string DayOfTicks(string ticks) =>
        _knownTicksSplit.TryGetValue(ticks, out var split) ? split.Day :
        DecomposeTicks(ticks) ? $"(ver-ticks-day {ticks})" : $"(div {ticks} {CalendarArithmetic.TicksPerDay})";

    /// <summary>The time of day of a non-negative tick count, as <see cref="DayOfTicks"/>.</summary>
    private string TimeOfDayOfTicks(string ticks) =>
        _knownTicksSplit.TryGetValue(ticks, out var split) ? split.TimeOfDay :
        DecomposeTicks(ticks) ? $"(ver-ticks-tod {ticks})" : $"(mod {ticks} {CalendarArithmetic.TicksPerDay})";

    private bool CanStateFactsAbout(string term) =>
        !(_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(term));

    /// <summary>Ties <c>ver-ticks-day</c> and <c>ver-ticks-tod</c> to the tick count <paramref name="t"/> (once per term); false where no assertion can mention it.</summary>
    private bool DecomposeTicks(string t)
    {
        if (!CanStateFactsAbout(t))
        {
            return false;
        }

        _types.EnsureGregorianFunctions();
        if (_statedFacts.Add("ver-ticks-parts " + t))
        {
            AssumeDomain(CalendarArithmetic.TicksDecompositionAxiom(t), PremiseKind.CalendarAxiom, "day and time of day of a tick count", Location.None);
        }

        return true;
    }

    /// <summary>Ties the <c>ver-time-*</c> parts to the time of day <paramref name="x"/> (once per term); false where no assertion can mention it.</summary>
    private bool DecomposeTimeOfDay(string x)
    {
        if (!CanStateFactsAbout(x))
        {
            return false;
        }

        _types.EnsureGregorianFunctions();
        if (_statedFacts.Add("ver-time-parts " + x))
        {
            AssumeDomain(CalendarArithmetic.TimeOfDayDecompositionAxiom(x), PremiseKind.CalendarAxiom, "parts of a time of day", Location.None);
        }

        return true;
    }

    /// <summary>The year, month and day of a day number built from them (a constructor, AddMonths, AddYears), stated where the parts form a valid date.</summary>
    private void StateDateParts(string n, string year, string month, string day, string valid)
    {
        if (!CanStateFactsAbout(n))
        {
            return;
        }

        // The parts are known, so the general tie of the day number (DateDecompositionAxiom) is not stated for it: it would
        // only add the division chain of a second day number for the solver to work through. Where the parts are not a valid
        // date (the constructor or AddMonths threw), the parts of the value are unknown, which is sound.
        _types.EnsureGregorianFunctions();
        _statedFacts.Add("ver-cal-parts " + n);

        var fact = $"(=> {valid} (and (= (ver-cal-y {n}) {year}) (= (ver-cal-m {n}) {month}) (= (ver-cal-d {n}) {day})))";
        if (_statedFacts.Add(fact))
        {
            AssumeDomain(fact, PremiseKind.CalendarAxiom, "Gregorian date of a constructed day number", Location.None);
        }
    }

    /// <summary>
    /// The members of <c>TimeOnly</c>, held as its ticks (0 to one day less a tick). <c>Add</c>, <c>AddHours</c> and
    /// <c>AddMinutes</c> wrap around midnight; <c>IsBetween</c> includes the start, excludes the end and wraps when the start is
    /// after the end.
    /// </summary>
    private bool TryLowerTimeOnlyInvocation(
        IInvocationOperation inv,
        SmtTypedTerm? recvTerm,
        IReadOnlyList<SmtTypedTerm> argValues,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth,
        Location loc,
        out SmtTypedTerm result)
    {
        result = default!;
        var method = inv.TargetMethod;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var day = CalendarArithmetic.TicksPerDay;

        if (method.IsStatic)
        {
            if (method.Name == "FromTimeSpan" && argValues.Count == 1 && CalendarArithmetic.Classify(method.Parameters[0].Type) == CalendarTypeKind.TimeSpan)
            {
                EmitTimeOnlyRangeObligation(argValues[0].Term, $"TimeOnly.FromTimeSpan argument out of range (0 to one day less a tick) in '{inv.Syntax}'", loc, gamma);
                result = new SmtTypedTerm(argValues[0].Term, method.ReturnType);
                return true;
            }

            if (method.Name == "FromDateTime" && argValues.Count == 1 && CalendarArithmetic.Classify(method.Parameters[0].Type) == CalendarTypeKind.DateTime)
            {
                result = new SmtTypedTerm(TimeOfDayOfTicks(argValues[0].Term), method.ReturnType);
                return true;
            }

            return false;
        }

        if (recvTerm is null)
        {
            return false;
        }

        var t = recvTerm.Term;
        if (method.Name == "ToTimeSpan" && argValues.Count == 0)
        {
            result = new SmtTypedTerm(t, method.ReturnType);
            return true;
        }

        if (method.Name == "Add" && argValues.Count == 1 && CalendarArithmetic.Classify(method.Parameters[0].Type) == CalendarTypeKind.TimeSpan)
        {
            result = new SmtTypedTerm($"(mod (+ {t} {argValues[0].Term}) {day})", method.ReturnType);
            return true;
        }

        if (method.Name is "AddHours" or "AddMinutes" && argValues.Count == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Double)
        {
            var ticksPerUnit = method.Name == "AddHours" ? CalendarArithmetic.TicksPerHour : CalendarArithmetic.TicksPerMinute;
            result = new SmtTypedTerm(LowerTimeOnlyAddUnits(t, GetOrderedArgOp(inv, 0), ticksPerUnit, method.Name, gamma, env, emitObligations, inlineDepth), method.ReturnType);
            return true;
        }

        if (method.Name == "IsBetween" && argValues.Count == 2)
        {
            var start = argValues[0].Term;
            var end = argValues[1].Term;
            result = new SmtTypedTerm($"(ite (<= {start} {end}) (and (<= {start} {t}) (< {t} {end})) (or (<= {start} {t}) (< {t} {end})))", boolType);
            return true;
        }

        return false;
    }

    /// <summary>
    /// <c>TimeOnly.AddHours(n)</c> and <c>AddMinutes(n)</c>: .NET adds <c>(long)(n * TicksPerUnit)</c> ticks, wrapping around
    /// midnight. For an integral count the double product is exact up to <see cref="CalendarArithmetic.ExactProductLimit"/>, and then so is the model; past
    /// that the double product rounds, and past the range of a long the conversion differs between runtimes (.NET 8 on x64
    /// gives long.MinValue, .NET 9 and later saturate), so the model only knows the result is some time of day (an uninterpreted
    /// function of the time and the count, which is the same within one run). A constant count is computed as .NET does.
    /// </summary>
    private string LowerTimeOnlyAddUnits(string time, IOperation argOp, long ticksPerUnit, string methodName, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var day = CalendarArithmetic.TicksPerDay;
        if (argOp.ConstantValue.HasValue && argOp.ConstantValue.Value is double d)
        {
            if (!CalendarArithmetic.TryConstantTicks(d, ticksPerUnit, dateTimeAdd: false, out var ticks))
            {
                throw new ContractLoweringException($"TimeOnly.{methodName}({d.ToString("R", CultureInfo.InvariantCulture)}) is outside the range the calendar model covers: the result differs between runtimes.");
            }

            return $"(mod (+ {time} {CalendarArithmetic.FormatLongInt(ticks)}) {day})";
        }

        var inner = argOp;
        while (inner is IConversionOperation conv && conv.Type?.SpecialType == SpecialType.System_Double && IsExactIntegralType(conv.Operand.Type))
        {
            inner = conv.Operand;
        }

        if (!IsExactIntegralType(inner.Type))
        {
            throw new ContractLoweringException(
                $"TimeOnly.{methodName} offset '{argOp.Syntax}' must be an integral value or exact finite constant (symbolic double offsets can be NaN/Infinity).");
        }

        var n = _translator.IntTermForIndex(LowerExpression(inner, gamma, env, emitObligations, inlineDepth));
        var exactLimit = CalendarArithmetic.ExactProductLimit(ticksPerUnit);
        var inexact = $"ver-timeonly-{methodName.ToLowerInvariant()}-inexact";
        if (!_decls.Contains($"(declare-fun {inexact} (Int Int) Int)"))
        {
            _decls.Add($"(declare-fun {inexact} (Int Int) Int)");
        }

        return $"(ite (and (<= (- {exactLimit}) {n}) (<= {n} {exactLimit})) (mod (+ {time} (* {n} {ticksPerUnit})) {day}) (mod ({inexact} {time} {n}) {day}))";
    }

    /// <summary>
    /// The .NET 9 overloads <c>TimeSpan.FromDays(days, hours, minutes, seconds, milliseconds, microseconds)</c>, <c>FromHours(hours, ...)</c>,
    /// <c>FromMinutes</c>, <c>FromSeconds</c> and <c>FromMilliseconds(milliseconds, microseconds)</c>: .NET sums the parts as microseconds
    /// in 128 bits and throws ArgumentOutOfRangeException unless the sum is within +-(long.MaxValue / 10); the ticks are ten times it.
    /// </summary>
    private SmtTypedTerm LowerMultiPartTimeSpan(IInvocationOperation inv, IMethodSymbol method, IReadOnlyList<SmtTypedTerm> argValues, Location loc, string gamma)
    {
        long[] microsecondsPer = [86_400_000_000L, 3_600_000_000L, 60_000_000L, 1_000_000L, 1_000L, 1L];
        var first = method.Name switch
        {
            "FromDays" => 0,
            "FromHours" => 1,
            "FromMinutes" => 2,
            "FromSeconds" => 3,
            _ => 4,
        };

        if (first + argValues.Count > microsecondsPer.Length)
        {
            throw new ContractLoweringException($"Unsupported overload '{method.ToDisplayString()}'.");
        }

        var parts = argValues.Select((a, i) => $"(* {_translator.IntTermForIndex(a)} {microsecondsPer[first + i]})");
        var total = $"(+ {string.Join(" ", parts)})";
        EmitSafetyObligation("Overflow", $"TimeSpan.{method.Name} total out of range in '{inv.Syntax}'", loc, gamma,
            $"(and (>= {total} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinMicroseconds)}) (<= {total} {CalendarArithmetic.TimeSpanMaxMicroseconds}))");
        return new SmtTypedTerm($"(* {total} {CalendarArithmetic.TicksPerMicrosecond})", method.ReturnType);
    }

    /// <summary>
    /// <c>t1 / t2</c> and <c>t1.Divide(t2)</c> of two TimeSpans: <c>t1.Ticks / (double)t2.Ticks</c>, a double (a zero divisor gives
    /// infinity or NaN). Each tick count becomes a double through its 64-bit vector, as in <see cref="LowerTimeSpanScale"/>.
    /// </summary>
    private SmtTypedTerm LowerTimeSpanQuotient(string dividend, string divisor, ITypeSymbol resultType)
    {
        var toDouble = SmtFloat.ToFp(SmtFloat.Double);
        var top = ToBitVec(dividend, 64, long.MinValue, long.MaxValue);
        var bottom = ToBitVec(divisor, 64, long.MinValue, long.MaxValue);
        return new SmtTypedTerm($"(fp.div {SmtFloat.Rne} ({toDouble} {SmtFloat.Rne} {top}) ({toDouble} {SmtFloat.Rne} {bottom}))", resultType);
    }

    private bool TryLowerCalendarBinaryOperator(
        BinaryOperatorKind kind,
        SmtTypedTerm left,
        SmtTypedTerm right,
        ITypeSymbol resultType,
        string gamma,
        Location loc,
        out SmtTypedTerm result)
    {
        result = default!;
        var lk = CalendarArithmetic.Classify(left.Type);
        var rk = CalendarArithmetic.Classify(right.Type);
        if (lk == CalendarTypeKind.None && rk == CalendarTypeKind.None)
        {
            return false;
        }

        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        // Comparisons between same calendar types
        if (lk == rk && kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals or
            BinaryOperatorKind.LessThan or BinaryOperatorKind.LessThanOrEqual or
            BinaryOperatorKind.GreaterThan or BinaryOperatorKind.GreaterThanOrEqual)
        {
            var l = lk == CalendarTypeKind.DateTimeOffset ? $"(dto_utc_ticks {left.Term})" : left.Term;
            var r = rk == CalendarTypeKind.DateTimeOffset ? $"(dto_utc_ticks {right.Term})" : right.Term;
            var expr = kind switch
            {
                BinaryOperatorKind.Equals => $"(= {l} {r})",
                BinaryOperatorKind.NotEquals => $"(not (= {l} {r}))",
                BinaryOperatorKind.LessThan => $"(< {l} {r})",
                BinaryOperatorKind.LessThanOrEqual => $"(<= {l} {r})",
                BinaryOperatorKind.GreaterThan => $"(> {l} {r})",
                BinaryOperatorKind.GreaterThanOrEqual => $"(>= {l} {r})",
                _ => throw new InvalidOperationException()
            };
            result = new SmtTypedTerm(expr, boolType);
            return true;
        }

        // DateTime +/- TimeSpan, DateTime - DateTime
        if (lk == CalendarTypeKind.DateTime && rk == CalendarTypeKind.TimeSpan &&
            kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract)
        {
            var op = kind == BinaryOperatorKind.Add ? "+" : "-";
            var next = $"({op} {left.Term} {right.Term})";
            EmitDateTimeRangeObligation(next, $"DateTime arithmetic out of range ({kind})", loc, gamma);
            result = new SmtTypedTerm(next, resultType);
            return true;
        }

        if (lk == CalendarTypeKind.DateTime && rk == CalendarTypeKind.DateTime && kind == BinaryOperatorKind.Subtract)
        {
            result = new SmtTypedTerm($"(- {left.Term} {right.Term})", resultType);
            return true;
        }

        // DateTimeOffset +/- TimeSpan, DateTimeOffset - DateTimeOffset
        if (lk == CalendarTypeKind.DateTimeOffset && rk == CalendarTypeKind.TimeSpan &&
            kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract)
        {
            var op = kind == BinaryOperatorKind.Add ? "+" : "-";
            var newUtc = $"({op} (dto_utc_ticks {left.Term}) {right.Term})";
            var off = $"(dto_offset_ticks {left.Term})";
            EmitDateTimeRangeObligation(newUtc, $"DateTimeOffset UTC arithmetic out of range ({kind})", loc, gamma);
            EmitDateTimeRangeObligation($"(+ {newUtc} {off})", $"DateTimeOffset local arithmetic out of range ({kind})", loc, gamma);
            result = new SmtTypedTerm($"(mk-VerDateTimeOffset {newUtc} {off})", resultType);
            return true;
        }

        if (lk == CalendarTypeKind.DateTimeOffset && rk == CalendarTypeKind.DateTimeOffset && kind == BinaryOperatorKind.Subtract)
        {
            result = new SmtTypedTerm($"(- (dto_utc_ticks {left.Term}) (dto_utc_ticks {right.Term}))", resultType);
            return true;
        }

        // TimeSpan * double, double * TimeSpan, TimeSpan / double
        if (lk == CalendarTypeKind.TimeSpan && rk == CalendarTypeKind.None && IsDoubleTerm(right) &&
            kind is BinaryOperatorKind.Multiply or BinaryOperatorKind.Divide)
        {
            result = LowerTimeSpanScale(left.Term, right.Term, kind == BinaryOperatorKind.Divide, resultType, gamma, loc);
            return true;
        }

        if (lk == CalendarTypeKind.None && rk == CalendarTypeKind.TimeSpan && IsDoubleTerm(left) && kind == BinaryOperatorKind.Multiply)
        {
            result = LowerTimeSpanScale(right.Term, left.Term, divide: false, resultType, gamma, loc);
            return true;
        }

        // TimeOnly - TimeOnly: the time from right to left, going forward: always 0 to one day less a tick.
        if (lk == CalendarTypeKind.TimeOnly && rk == CalendarTypeKind.TimeOnly && kind == BinaryOperatorKind.Subtract)
        {
            result = new SmtTypedTerm($"(mod (- {left.Term} {right.Term}) {CalendarArithmetic.TicksPerDay})", resultType);
            return true;
        }

        // TimeSpan / TimeSpan: a double.
        if (lk == CalendarTypeKind.TimeSpan && rk == CalendarTypeKind.TimeSpan && kind == BinaryOperatorKind.Divide)
        {
            result = LowerTimeSpanQuotient(left.Term, right.Term, resultType);
            return true;
        }

        // TimeSpan +/- TimeSpan
        if (lk == CalendarTypeKind.TimeSpan && rk == CalendarTypeKind.TimeSpan &&
            kind is BinaryOperatorKind.Add or BinaryOperatorKind.Subtract)
        {
            var op = kind == BinaryOperatorKind.Add ? "+" : "-";
            var next = $"({op} {left.Term} {right.Term})";
            EmitTimeSpanRangeObligation(next, $"TimeSpan arithmetic overflow ({kind})", loc, gamma);
            result = new SmtTypedTerm(next, resultType);
            return true;
        }

        return false;
    }

    private bool IsDoubleTerm(SmtTypedTerm term) => term.Type.SpecialType == SpecialType.System_Double && SmtFloat.IsFloatSort(_types.GetSort(term.Type));

    /// <summary>
    /// <c>TimeSpan * double</c> and <c>TimeSpan / double</c>. .NET computes <c>Math.Round((double)ticks * factor)</c> (or <c>/ divisor</c>) and
    /// throws <c>ArgumentException</c> when the factor is NaN, and <c>OverflowException</c> when the rounded value is NaN or
    /// outside the range of a long (2^63 itself passes and gives <c>TimeSpan.MaxValue</c>). Both are obligations; the result is
    /// the rounded value as ticks.
    /// <para>
    /// The encoding avoids the Int to floating-point bridges Z3 handles worst (#311). The tick count reaches the double through
    /// the 64-bit vector of the long (<c>ToBitVec</c>, as every <c>(double)long</c> conversion does), and the rounded result
    /// comes back through <c>fp.to_sbv</c> (as every double to long conversion does) rather than <c>to_int (fp.to_real ...)</c>.
    /// No <c>fp.roundToIntegral</c> is needed. Let <c>p</c> be the unrounded double product (or quotient) and
    /// <c>L = 2^63</c>. Every double of magnitude 2^53 or more is an integer, so rounding to an integer is monotone,
    /// leaves <c>L</c> and every double above it unchanged, and maps <c>p</c> to <c>L</c> only when <c>p</c> is <c>L</c>:
    /// <c>round(p) &lt;= L</c> exactly when <c>p &lt;= L</c> (both false for NaN), <c>round(p) &gt;= -L</c> exactly when
    /// <c>p &gt;= -L</c>, and <c>round(p) = L</c> exactly when <c>p = L</c>. Below <c>L</c>, <c>fp.to_sbv</c> with
    /// <c>RNE</c> rounds the same way <c>Math.Round</c> does (to nearest, ties to even) and is exact on the range of a long.
    /// Where the range obligation fails the value is unspecified, which only matters on a path that is already reported.
    /// </para>
    /// </summary>
    private SmtTypedTerm LowerTimeSpanScale(string ticks, string factor, bool divide, ITypeSymbol resultType, string gamma, Location loc)
    {
        const string sort = SmtFloat.Double;
        var asDouble = $"({SmtFloat.ToFp(sort)} {SmtFloat.Rne} {ToBitVec(ticks, 64, long.MinValue, long.MaxValue)})";
        var scaled = $"({(divide ? "fp.div" : "fp.mul")} {SmtFloat.Rne} {asDouble} {factor})";
        var limit = SmtFloat.ExactIntegerLiteral(BigInteger.One << 63, sort)!;
        EmitSafetyObligation("Precondition", $"TimeSpan {(divide ? "division" : "multiplication")} by NaN throws ArgumentException", loc, gamma,
            $"(not (fp.isNaN {factor}))");
        EmitSafetyObligation("Overflow", $"TimeSpan {(divide ? "division" : "multiplication")} result outside the TimeSpan range throws OverflowException", loc, gamma,
            $"(or (fp.isNaN {factor}) (and (fp.leq {scaled} {limit}) (fp.geq {scaled} (fp.neg {limit}))))");
        var rounded = FromBitVec($"((_ fp.to_sbv 64) {SmtFloat.Rne} {scaled})", 64, signed: true);
        return new SmtTypedTerm(
            $"(ite (fp.eq {scaled} {limit}) {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMaxTicks)} {rounded})", resultType);
    }

    /// <summary>How .NET turns a double count of units into ticks: <c>DateTime.AddX</c> and <c>TimeSpan.FromX</c> use different arithmetic.</summary>
    private enum FractionRule { DateTimeAdd, TimeSpanFrom }

    private const FractionRule DateTimeAdd = FractionRule.DateTimeAdd;
    private const FractionRule TimeSpanFrom = FractionRule.TimeSpanFrom;

    private string LowerExactTickDelta(
        IOperation argOp,
        long ticksPerUnit,
        FractionRule rule,
        string gamma,
        BlockEnv env,
        bool emitObligations,
        int inlineDepth)
    {
        // Unwrap implicit int/long -> double conversion so integral day/hour/second counts stay exact integer arithmetic!
        var inner = argOp;
        while (inner is IConversionOperation conv &&
               conv.Type?.SpecialType == SpecialType.System_Double &&
               IsExactIntegralType(conv.Operand.Type))
        {
            inner = conv.Operand;
        }

        if (IsExactIntegralType(inner.Type))
        {
            var intVal = _translator.IntTermForIndex(LowerExpression(inner, gamma, env, emitObligations, inlineDepth));
            var exact = $"(* {intVal} {ticksPerUnit})";
            var limit = CalendarArithmetic.ExactProductLimit(ticksPerUnit);
            if (rule == FractionRule.TimeSpanFrom && !ReferenceEquals(inner, argOp) &&
                inner.Type?.SpecialType is SpecialType.System_Int64 or SpecialType.System_UInt64 && limit < long.MaxValue / ticksPerUnit)
            {
                // TimeSpan.FromX(double) of a long (the .NET 8 binding of FromMinutes, FromSeconds, FromMilliseconds and
                // FromMicroseconds): .NET multiplies in double, which rounds once |n| passes the limit. The tick count is then
                // only known to be in range when the exact product is (a rounded product of an in-range value stays within
                // +-2^63, and 2^63 itself gives TimeSpan.MaxValue); an exact product out of range keeps the range obligation.
                var inexact = $"ver-timespan-from-inexact-{ticksPerUnit}";
                if (!_decls.Contains($"(declare-fun {inexact} (Int) Int)"))
                {
                    _decls.Add($"(declare-fun {inexact} (Int) Int)");
                }

                var min = CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks);
                var max = CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMaxTicks);
                var guess = $"({inexact} {intVal})";
                var clamped = $"(ite (< {guess} {min}) {min} (ite (> {guess} {max}) {max} {guess}))";
                return $"(ite (and (<= (- {limit}) {intVal}) (<= {intVal} {limit})) {exact} (ite (and (<= {min} {exact}) (<= {exact} {max})) {clamped} {exact}))";
            }

            return exact;
        }

        // A constant double: .NET turns it into ticks with its own double arithmetic, which is reproduced here exactly
        // (and checked against the real runtimes in the tests). Anything the model is unsure about is rejected.
        if (argOp.ConstantValue.HasValue && argOp.ConstantValue.Value is double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
            {
                throw new ContractLoweringException("Non-finite floating-point calendar offset is not supported.");
            }

            if (!CalendarArithmetic.TryConstantTicks(d, ticksPerUnit, rule == FractionRule.DateTimeAdd, out var ticks))
            {
                throw new ContractLoweringException($"Floating-point calendar offset '{d}' is outside the range the calendar model covers.");
            }

            return CalendarArithmetic.FormatLongInt(ticks);
        }

        throw new ContractLoweringException(
            $"Calendar offset '{argOp.Syntax}' must be an integral value or exact finite constant (symbolic double offsets can be NaN/Infinity).");
    }

    private static bool IsExactIntegralType(ITypeSymbol? type) =>
        type?.SpecialType is
            SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64;

    private void EmitDateOnlyRangeObligation(string dayNumTerm, string desc, Location loc, string gamma)
    {
        EmitSafetyObligation(
            "Overflow",
            desc,
            loc,
            gamma,
            $"(and (>= {dayNumTerm} {CalendarArithmetic.DateOnlyMinDayNumber}) (<= {dayNumTerm} {CalendarArithmetic.DateOnlyMaxDayNumber}))");
    }

    private void EmitDateTimeRangeObligation(string ticksTerm, string desc, Location loc, string gamma)
    {
        EmitSafetyObligation(
            "Overflow",
            desc,
            loc,
            gamma,
            $"(and (>= {ticksTerm} {CalendarArithmetic.DateTimeMinTicks}) (<= {ticksTerm} {CalendarArithmetic.DateTimeMaxTicks}))");
    }

    private void EmitTimeOnlyRangeObligation(string ticksTerm, string desc, Location loc, string gamma) =>
        EmitSafetyObligation("Overflow", desc, loc, gamma, $"(and (>= {ticksTerm} 0) (<= {ticksTerm} {CalendarArithmetic.TimeOnlyMaxTicks}))");

    /// <summary>An SMT integer literal (<c>42</c> or <c>(- 42)</c>) as its value, or false for any other term.</summary>
    private static bool TryParseIntLiteral(string term, out BigInteger value)
    {
        value = default;
        var t = term.Trim();
        var negative = false;
        if (t.StartsWith("(- ", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal))
        {
            negative = true;
            t = t.Substring(3, t.Length - 4).Trim();
        }

        if (t.Length == 0 || !t.All(char.IsDigit) || !BigInteger.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        if (negative) value = -value;
        return true;
    }

    private static string FormatInt(BigInteger value) => CalendarArithmetic.FormatBigInt(value);

    /// <summary>
    /// The ticks of a day number and a time of day: <c>day * TicksPerDay + time</c>, folded when both are literals. Where the time
    /// is in a day, the date and time of the result are those two (stated, so that reading <c>Year</c> or <c>Hour</c> of the
    /// result meets the parts it was built from without the solver having to divide).
    /// </summary>
    private string TicksOf(string day, string timeOfDay)
    {
        var ticks = FoldIfConstant($"(+ (* {day} {CalendarArithmetic.TicksPerDay}) {timeOfDay})");
        if (!ticks.StartsWith("(", StringComparison.Ordinal) ||
            _inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0 || BoundNameToken.IsMatch(ticks))
        {
            return ticks;
        }

        _knownTicksSplit[ticks] = (day, timeOfDay);
        if (!DecomposeTicks(ticks))
        {
            return ticks;
        }

        var fact = $"(=> (and (<= 0 {timeOfDay}) (< {timeOfDay} {CalendarArithmetic.TicksPerDay})) (and (= (ver-ticks-day {ticks}) {day}) (= (ver-ticks-tod {ticks}) {timeOfDay})))";
        if (_statedFacts.Add(fact))
        {
            AssumeDomain(fact, PremiseKind.CalendarAxiom, "date and time of a DateTime built from them", Location.None);
        }

        return ticks;
    }

    /// <summary>A sum of products of integer literals (<c>(+ (* a b) c)</c>), folded to one literal; any other term is kept.</summary>
    private static string FoldIfConstant(string term)
    {
        var m = System.Text.RegularExpressions.Regex.Match(term, @"^\(\+ \(\* (?<a>\S+) (?<b>\S+)\) (?<c>\S+)\)$");
        return m.Success && TryParseIntLiteral(m.Groups["a"].Value, out var a) && TryParseIntLiteral(m.Groups["b"].Value, out var b) &&
               TryParseIntLiteral(m.Groups["c"].Value, out var c)
            ? FormatInt(a * b + c)
            : term;
    }

    /// <summary>
    /// The day number of <c>new DateOnly(y, m, d)</c> (and of the date of <c>new DateTime(y, m, d, ...)</c>): a literal for a
    /// valid constant date; otherwise the Gregorian day number, with the obligations that the year is 1..9999, the month 1..12
    /// and the day within the month (each throws ArgumentOutOfRangeException).
    /// </summary>
    private string LowerDateArguments(string year, string month, string day, string typeName, SyntaxNode syntax, Location loc, string gamma)
    {
        if (TryParseIntLiteral(year, out var cy) && TryParseIntLiteral(month, out var cm) && TryParseIntLiteral(day, out var cd) &&
            cy >= 1 && cy <= 9999 && cm >= 1 && cm <= 12 && cd >= 1 && cd <= 31 &&
            CalendarArithmetic.TryComputeDayNumber((int)cy, (int)cm, (int)cd, out var dayNumber))
        {
            return dayNumber.ToString(CultureInfo.InvariantCulture);
        }

        _types.EnsureGregorianFunctions();
        var validYear = $"(and (<= 1 {year}) (<= {year} 9999))";
        var validMonth = $"(and (<= 1 {month}) (<= {month} 12))";
        var validDay = $"(and (<= 1 {day}) (<= {day} (ver-cal-days-in-month {year} {month})))";
        EmitSafetyObligation("Precondition", $"{typeName} year must be 1..9999 in '{syntax}'", loc, gamma, validYear);
        EmitSafetyObligation("Precondition", $"{typeName} month must be 1..12 in '{syntax}'", loc, gamma, validMonth);
        EmitSafetyObligation("Precondition", $"{typeName} day must be within the month in '{syntax}'", loc, gamma, validDay);
        var dayNumberTerm = $"(ver-cal-day-number {year} {month} {day})";
        StateDateParts(dayNumberTerm, year, month, day, $"(and {validYear} {validMonth} {validDay})");
        return dayNumberTerm;
    }

    private static readonly (string Name, long TicksPerUnit, int Limit)[] TimeParts =
    [
        ("hour", CalendarArithmetic.TicksPerHour, 24),
        ("minute", CalendarArithmetic.TicksPerMinute, 60),
        ("second", CalendarArithmetic.TicksPerSecond, 60),
        ("millisecond", CalendarArithmetic.TicksPerMillisecond, 1000),
        ("microsecond", CalendarArithmetic.TicksPerMicrosecond, 1000),
    ];

    /// <summary>
    /// The ticks of the time of day <c>(hour, minute[, second[, millisecond[, microsecond]]])</c> of a <c>TimeOnly</c>, <c>DateTime</c>
    /// or <c>DateTimeOffset</c> constructor, with the obligation that each part is in its range (ArgumentOutOfRangeException).
    /// </summary>
    private string LowerTimeArguments(string[] parts, string typeName, SyntaxNode syntax, Location loc, string gamma)
    {
        var terms = new List<string>();
        BigInteger constant = 0;
        var allConstant = true;
        for (var i = 0; i < parts.Length; i++)
        {
            var (name, ticksPerUnit, limit) = TimeParts[i];
            var part = parts[i];
            if (TryParseIntLiteral(part, out var c) && c >= 0 && c < limit)
            {
                constant += c * ticksPerUnit;
            }
            else
            {
                allConstant = false;
                EmitSafetyObligation("Precondition", $"{typeName} {name} must be 0..{limit - 1} in '{syntax}'", loc, gamma, $"(and (<= 0 {part}) (< {part} {limit}))");
            }

            terms.Add($"(* {part} {ticksPerUnit})");
        }

        if (allConstant)
        {
            return FormatInt(constant);
        }

        var timeOfDay = $"(+ {string.Join(" ", terms)})";
        StateTimeParts(timeOfDay, parts);
        return timeOfDay;
    }

    private static readonly string[] TimeComponentNames = ["Hour", "Minute", "Second", "Millisecond", "Microsecond", "Nanosecond"];

    /// <summary>
    /// The hour, minute, second... of a time of day built from them (a constructor), stated where each part is in its range:
    /// reading them back would otherwise make the solver divide a sum of symbolic multiples of large constants, which can
    /// take it tens of millions of steps. The parts left out are 0 (and so is the nanosecond, below a microsecond).
    /// </summary>
    private void StateTimeParts(string timeOfDay, string[] parts)
    {
        if (!DecomposeTimeOfDay(timeOfDay))
        {
            return;
        }

        var valid = string.Join(" ", parts.Select((p, i) => $"(<= 0 {p}) (< {p} {TimeParts[i].Limit})"));
        var equalities = TimeComponentNames.Select((name, i) =>
            $"(= {ContractExpressionTranslator.TimePartFunction(timeOfDay, name)} {(i < parts.Length ? parts[i] : "0")})");
        var fact = $"(=> (and {valid}) (and {string.Join(" ", equalities)}))";
        if (_statedFacts.Add(fact))
        {
            AssumeDomain(fact, PremiseKind.CalendarAxiom, "parts of a time of day built from them", Location.None);
        }
    }

    /// <summary>
    /// A <c>DateTimeOffset</c> built from a clock time in ticks and an offset (a TimeSpan in ticks): the offset must be whole
    /// minutes (ArgumentException) and within +-14 hours (ArgumentOutOfRangeException), and the UTC time, clock minus offset,
    /// within the DateTime range (ArgumentOutOfRangeException). The clock's own range is the caller's to check.
    /// </summary>
    private string LowerOffsetDateTime(string clock, string offset, string what, SyntaxNode syntax, Location loc, string gamma)
    {
        EmitOffsetObligations(offset, what, syntax, loc, gamma);
        var utc = $"(- {clock} {offset})";
        EmitDateTimeRangeObligation(utc, $"{what} UTC time (clock time minus offset) out of range in '{syntax}'", loc, gamma);
        return RecordClock($"(mk-VerDateTimeOffset {utc} {offset})", clock);
    }

    /// <summary>Records that the DateTimeOffset term <paramref name="value"/> has the clock time <paramref name="clock"/> (see <see cref="_knownClock"/>).</summary>
    private string RecordClock(string value, string clock)
    {
        if (CanStateFactsAbout(value))
        {
            _knownClock[value] = clock;
        }

        return value;
    }

    private void EmitOffsetObligations(string offset, string what, SyntaxNode syntax, Location loc, string gamma)
    {
        EmitSafetyObligation("Precondition", $"{what} offset must be a whole number of minutes in '{syntax}'", loc, gamma,
            $"(= (mod {offset} {CalendarArithmetic.TicksPerMinute}) 0)");
        EmitSafetyObligation("Precondition", $"{what} offset must be within -14:00..+14:00 in '{syntax}'", loc, gamma,
            $"(and (>= {offset} {CalendarArithmetic.FormatLongInt(-CalendarArithmetic.MaxOffsetTicks)}) (<= {offset} {CalendarArithmetic.MaxOffsetTicks}))");
    }

    private void EmitTimeSpanRangeObligation(string ticksTerm, string desc, Location loc, string gamma)
    {
        EmitSafetyObligation(
            "Overflow",
            desc,
            loc,
            gamma,
            $"(and (>= {ticksTerm} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMinTicks)}) (<= {ticksTerm} {CalendarArithmetic.FormatLongInt(CalendarArithmetic.TimeSpanMaxTicks)}))");
    }
}
