using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// Culture-invariant ToString formatting (#227):
// - bool.ToString() / ToString(InvariantCulture): exact "True" / "False".
// - Integers (8..128 bits, signed/unsigned, nint/nuint) with CultureInfo.InvariantCulture: exact (str.from_int ...), guarding negative values because SMT-LIB str.from_int returns "" for negatives.
// - decimal.ToString(CultureInfo.InvariantCulture) without fixed precision: fresh non-null, non-empty string on symbolic values (because 1.0m == 1.00m in Real while their "G" strings differ!).
// - decimal.ToString("F0".."F8", CultureInfo.InvariantCulture): deterministic function of Real with exact lower bound on length.
// - DateOnly, TimeOnly, DateTime (Kind-independent formats only), DateTimeOffset, TimeSpan, Guid: exact literal folding when constant, deterministic uninterpreted function + length guarantees when symbolic.

internal sealed partial class CfgSsaLowerer
{
    private readonly HashSet<string> _declaredFormatFunctions = new(StringComparer.Ordinal);

    private static readonly Regex DateTimeOffsetCtorRegex =
        new(@"^\(mk-VerDateTimeOffset (?<u>\S+|\(- \d+\)) (?<o>\S+|\(- \d+\))\)$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal bool LowerInvariantFormatMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.InvariantFormat);
        result = default!;
        if (site.Invocation is not { } inv || inv.TargetMethod.Name != "ToString" || inv.Instance is null || site.Env is null)
        {
            return false;
        }

        if (!BclTrust.GateHolds(site.Entry!, inv))
        {
            return false;
        }

        string? formatSpec = null;
        foreach (var arg in inv.Arguments)
        {
            if (arg.Parameter?.Type.SpecialType == SpecialType.System_String)
            {
                var c = SkipConversionOperations(arg.Value).ConstantValue;
                if (c is not { HasValue: true, Value: string fs })
                {
                    return false;
                }

                formatSpec = fs;
            }
        }

        var strType = _compilation.GetSpecialType(SpecialType.System_String);
        bool TryFormatIntegral(SmtTypedTerm intRecv, out SmtTypedTerm formatted)
        {
            if (TryGetIntegralBounds(intRecv.Type, out var min, out _, out _, out _) && intRecv.Type.TypeKind != TypeKind.Enum)
            {
                var intTerm = _translator.IntTermForIndex(intRecv);
                if (TryParseIntLiteral(intTerm, out var intVal))
                {
                    formatted = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(intVal.ToString(CultureInfo.InvariantCulture))})", strType);
                    return true;
                }

                var rawExpr = min >= 0
                    ? $"(str.from_int {intTerm})"
                    : $"(ite (< {intTerm} 0) (str.++ \"-\" (str.from_int (- {intTerm}))) (str.from_int {intTerm}))";
                formatted = new SmtTypedTerm($"(str-val {rawExpr})", strType);
                return true;
            }

            formatted = default!;
            return false;
        }

        if (IsNativeInteger(inv.TargetMethod.ContainingType) || (inv.Instance.Type is { } instType && IsNativeInteger(instType)))
        {
            return TryAtEachNativeWidth(site.Gamma, (string effectiveGamma, out SmtTypedTerm r) =>
            {
                var nativeRecv = _translator.UnwrapRefinedIfApplicable(
                    LowerExpression(inv.Instance, effectiveGamma, site.Env, site.EmitObligations, site.InlineDepth));
                return TryFormatIntegral(nativeRecv, out r);
            }, out result);
        }

        var recv = _translator.UnwrapRefinedIfApplicable(
            LowerExpression(inv.Instance, site.Gamma, site.Env, site.EmitObligations, site.InlineDepth));
        var recvType = recv.Type;
        var loc = site.Location;

        if (recvType.SpecialType == SpecialType.System_Boolean)
        {
            var strExpr = recv.Term == "true" ? "\"True\"" : recv.Term == "false" ? "\"False\"" : $"(ite {recv.Term} \"True\" \"False\")";
            result = new SmtTypedTerm($"(str-val {strExpr})", strType);
            return true;
        }

        if (TryFormatIntegral(recv, out result))
        {
            return true;
        }

        if (recvType.SpecialType == SpecialType.System_Decimal)
        {
            var rawConstant = SkipConversionOperations(inv.Instance).ConstantValue;
            if (formatSpec is null)
            {
                // Non-fixed decimal.ToString(CultureInfo.InvariantCulture) depends on hidden trailing zeros (1.0m vs 1.00m).
                // Only fold when Roslyn preserves the exact C# decimal constant (preserving its scale bits).
                if (rawConstant is { HasValue: true, Value: decimal exactDec })
                {
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(exactDec.ToString(CultureInfo.InvariantCulture))})", strType);
                    return true;
                }

                if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
                {
                    throw new ContractLoweringException($"'{inv.Syntax}' depends on hidden decimal scale and is not supported inside a specification or quantifier.");
                }

                var decFmtSym = $"fmt_dec_{++_ssaCounter}";
                _decls.Add($"(declare-const {decFmtSym} String)");
                AddAssertion($"(> (str.len {decFmtSym}) 0)", "FormatAxiom", "decimal.ToString non-empty", loc);
                result = new SmtTypedTerm($"(str-val {decFmtSym})", strType);
                return true;
            }

            if (rawConstant is { HasValue: true, Value: decimal fixedDec })
            {
                result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(fixedDec.ToString(formatSpec, CultureInfo.InvariantCulture))})", strType);
                return true;
            }

            if (TryParseDecimalLiteralTerm(recv.Term, out var realDec))
            {
                result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(realDec.ToString(formatSpec, CultureInfo.InvariantCulture))})", strType);
                return true;
            }

            var digits = int.Parse(formatSpec.Substring(1), CultureInfo.InvariantCulture);
            var minLen = digits == 0 ? 1 : digits + 2;
            var decFn = EnsureFormatFunction($"ver-fmt-dec-{formatSpec}", "Real");
            var callTerm = $"({decFn} {recv.Term})";
            EmitLengthConstraintIfOutsideQuantifier(callTerm, $"format_{formatSpec}", minLen, exact: false, loc);
            result = new SmtTypedTerm($"(str-val {callTerm})", strType);
            return true;
        }

        if (recvType.OriginalDefinition.ToDisplayString() == "System.Guid")
        {
            var fmt = formatSpec ?? "D";
            var len = fmt == "N" ? 32 : fmt == "D" ? 36 : 38;
            if (TryParseIntLiteral(recv.Term, out var gVal) && gVal >= 0 && gVal <= MaxGuidBigInt)
            {
                var text = BigIntToGuid(gVal).ToString(fmt);
                result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                return true;
            }

            var guidFn = EnsureFormatFunction($"ver-fmt-guid-{fmt}", "Int");
            var callTerm = $"({guidFn} {recv.Term})";
            EmitLengthConstraintIfOutsideQuantifier(callTerm, $"Guid.ToString(\"{fmt}\")", len, exact: true, loc);
            result = new SmtTypedTerm($"(str-val {callTerm})", strType);
            return true;
        }

        var cal = CalendarArithmetic.Classify(recvType);
        switch (cal)
        {
            case CalendarTypeKind.DateOnly:
            {
                var tag = formatSpec is "O" or "yyyy-MM-dd" ? "iso" : "inv";
                if (TryParseIntLiteral(recv.Term, out var dayNum) &&
                    dayNum >= CalendarArithmetic.DateOnlyMinDayNumber &&
                    dayNum <= CalendarArithmetic.DateOnlyMaxDayNumber)
                {
                    var dt = new DateTime((long)dayNum * CalendarArithmetic.TicksPerDay, DateTimeKind.Unspecified);
                    var text = tag == "iso"
                        ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : dt.ToString("d", CultureInfo.InvariantCulture);
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                    return true;
                }

                var dateFn = EnsureFormatFunction($"ver-fmt-dateonly-{tag}", "Int");
                var callTerm = $"({dateFn} {recv.Term})";
                EmitLengthConstraintIfOutsideQuantifier(callTerm, "DateOnly.ToString", 10, exact: true, loc);
                result = new SmtTypedTerm($"(str-val {callTerm})", strType);
                return true;
            }

            case CalendarTypeKind.TimeOnly:
            {
                var (tag, len, clrFmt) = formatSpec switch
                {
                    "O" => ("O", 16, "HH:mm:ss.fffffff"),
                    "HH:mm:ss" => ("hms", 8, "HH:mm:ss"),
                    _ => ("hm", 5, "HH:mm"),
                };
                if (TryParseIntLiteral(recv.Term, out var ticks) &&
                    ticks >= 0 &&
                    ticks <= CalendarArithmetic.TimeOnlyMaxTicks)
                {
                    var dt = new DateTime((long)ticks, DateTimeKind.Unspecified);
                    var text = dt.ToString(clrFmt, CultureInfo.InvariantCulture);
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                    return true;
                }

                var timeFn = EnsureFormatFunction($"ver-fmt-timeonly-{tag}", "Int");
                var callTerm = $"({timeFn} {recv.Term})";
                EmitLengthConstraintIfOutsideQuantifier(callTerm, "TimeOnly.ToString", len, exact: true, loc);
                result = new SmtTypedTerm($"(str-val {callTerm})", strType);
                return true;
            }

            case CalendarTypeKind.DateTime:
            {
                if (formatSpec is null) return false;
                var (tag, len) = formatSpec switch
                {
                    "s" => ("s", 19),
                    "yyyy-MM-ddTHH:mm:ss" => ("s", 19),
                    "yyyy-MM-dd HH:mm:ss" => ("sp", 19),
                    "yyyy-MM-dd" => ("d", 10),
                    "HH:mm:ss" => ("t", 8),
                    _ => (string.Empty, 0),
                };
                if (len == 0) return false;

                if (TryParseIntLiteral(recv.Term, out var ticks) &&
                    ticks >= CalendarArithmetic.DateTimeMinTicks &&
                    ticks <= CalendarArithmetic.DateTimeMaxTicks)
                {
                    var text = new DateTime((long)ticks, DateTimeKind.Unspecified).ToString(formatSpec, CultureInfo.InvariantCulture);
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                    return true;
                }

                var dtFn = EnsureFormatFunction($"ver-fmt-datetime-{tag}", "Int");
                var callTerm = $"({dtFn} {recv.Term})";
                EmitLengthConstraintIfOutsideQuantifier(callTerm, $"DateTime.ToString(\"{formatSpec}\")", len, exact: true, loc);
                result = new SmtTypedTerm($"(str-val {callTerm})", strType);
                return true;
            }

            case CalendarTypeKind.DateTimeOffset:
            {
                if (formatSpec is null) return false;
                var (tag, len) = formatSpec switch
                {
                    "O" => ("O", 33),
                    "s" => ("s", 19),
                    "yyyy-MM-ddTHH:mm:ss" => ("s", 19),
                    "yyyy-MM-dd" => ("d", 10),
                    "HH:mm:ss" => ("t", 8),
                    _ => (string.Empty, 0),
                };
                if (len == 0) return false;

                var m = DateTimeOffsetCtorRegex.Match(recv.Term);
                if (m.Success &&
                    TryParseIntLiteral(m.Groups["u"].Value, out var utc) &&
                    TryParseIntLiteral(m.Groups["o"].Value, out var off) &&
                    utc >= CalendarArithmetic.DateTimeMinTicks && utc <= CalendarArithmetic.DateTimeMaxTicks &&
                    off >= -CalendarArithmetic.MaxOffsetTicks && off <= CalendarArithmetic.MaxOffsetTicks &&
                    utc + off >= CalendarArithmetic.DateTimeMinTicks && utc + off <= CalendarArithmetic.DateTimeMaxTicks)
                {
                    var dto = new DateTimeOffset((long)(utc + off), new TimeSpan((long)off));
                    var text = dto.ToString(formatSpec, CultureInfo.InvariantCulture);
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                    return true;
                }

                var dtoFn = EnsureFormatFunction($"ver-fmt-dto-{tag}", "VerDateTimeOffset");
                var callTerm = $"({dtoFn} {recv.Term})";
                EmitLengthConstraintIfOutsideQuantifier(callTerm, $"DateTimeOffset.ToString(\"{formatSpec}\")", len, exact: true, loc);
                result = new SmtTypedTerm($"(str-val {callTerm})", strType);
                return true;
            }

            case CalendarTypeKind.TimeSpan:
            {
                var fmt = formatSpec ?? "c";
                var minLen = fmt == "g" ? 7 : 8;
                if (TryParseIntLiteral(recv.Term, out var ticks) &&
                    ticks >= CalendarArithmetic.TimeSpanMinTicks &&
                    ticks <= CalendarArithmetic.TimeSpanMaxTicks)
                {
                    var text = new TimeSpan((long)ticks).ToString(fmt, CultureInfo.InvariantCulture);
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                    return true;
                }

                var tsFn = EnsureFormatFunction($"ver-fmt-timespan-{fmt}", "Int");
                var callTerm = $"({tsFn} {recv.Term})";
                EmitLengthConstraintIfOutsideQuantifier(callTerm, $"TimeSpan.ToString(\"{fmt}\")", minLen, exact: false, loc);
                result = new SmtTypedTerm($"(str-val {callTerm})", strType);
                return true;
            }
        }

        return false;
    }

    private string EnsureFormatFunction(string fnName, string argSort)
    {
        if (_declaredFormatFunctions.Add(fnName))
        {
            _decls.Add($"(declare-fun {fnName} ({argSort}) String)");
        }

        return fnName;
    }

    private void EmitLengthConstraintIfOutsideQuantifier(string strTerm, string desc, int len, bool exact, Location loc)
    {
        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            return;
        }

        var op = exact ? "=" : ">=";
        var assertion = $"({op} (str.len {strTerm}) {len.ToString(CultureInfo.InvariantCulture)})";
        if (_statedFacts.Add(assertion))
        {
            AddAssertion(assertion, "FormatAxiom", $"{desc} length constraint", loc);
        }
    }

    private static bool TryParseDecimalLiteralTerm(string term, out decimal value)
    {
        value = 0m;
        var t = term.Trim();
        var negative = false;
        if (t.StartsWith("(- ", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal))
        {
            negative = true;
            t = t.Substring(3, t.Length - 4).Trim();
        }

        if (t.StartsWith("(/ ", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal))
        {
            var inner = t.Substring(3, t.Length - 4).Trim();
            var sp = inner.IndexOf(' ');
            if (sp > 0 &&
                decimal.TryParse(inner.Substring(0, sp), NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
                decimal.TryParse(inner.Substring(sp + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var den) &&
                den != 0m)
            {
                value = num / den;
                if (negative) value = -value;
                return true;
            }

            return false;
        }

        if (decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            if (negative) value = -value;
            return true;
        }

        return false;
    }
}
