using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
// - DateOnly, TimeOnly, DateTime (Kind-independent formats only), DateTimeOffset, TimeSpan, Guid: a constant is formatted by InvariantText's own code (not the analyzer host's), a symbolic value by a deterministic uninterpreted function with length guarantees.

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
                // At most a sign and 39 digits (Int128), which Z3 does not derive from str.from_int by itself (#272). Stated for the
                // values an integer holds, so a value on a path after a failed check cannot contradict it.
                if (_inQuantifierDepth == 0 && _inSpecQuantifierDepth == 0 && _assertionBinders.Count == 0)
                {
                    var lengthFact = $"(=> (< (abs {intTerm}) 1000000000000000000000000000000000000000) (<= (str.len {rawExpr}) 40))";
                    if (_statedFacts.Add(lengthFact))
                    {
                        AssumeModelled(lengthFact, PremiseKind.FormatAxiom, $"{intRecv.Type.Name}.ToString length", site.Location);
                    }
                }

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
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(InvariantText.FormatDecimalGeneral(exactDec))})", strType);
                    return true;
                }

                if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
                {
                    throw new ContractLoweringException($"'{inv.Syntax}' depends on hidden decimal scale and is not supported inside a specification or quantifier.");
                }

                var decFmtSym = $"fmt_dec_{++_ssaCounter}";
                _decls.Add($"(declare-const {decFmtSym} String)");
                // At most a sign, 29 digits and the point: "-7.9228162514264337593543950335" or "-0.0000000000000000000000000001", 31 chars (#272).
                AssumeModelled($"(and (> (str.len {decFmtSym}) 0) (<= (str.len {decFmtSym}) 31))", PremiseKind.FormatAxiom, "decimal.ToString length", loc);
                result = new SmtTypedTerm($"(str-val {decFmtSym})", strType);
                return true;
            }

            var digits = int.Parse(formatSpec.Substring(1), CultureInfo.InvariantCulture);
            if (rawConstant is { HasValue: true, Value: decimal fixedDec })
            {
                result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(InvariantText.FormatDecimalFixed(fixedDec, digits))})", strType);
                return true;
            }

            if (TryParseDecimalLiteralTerm(recv.Term, out var realDec))
            {
                result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(InvariantText.FormatDecimalFixed(realDec, digits))})", strType);
                return true;
            }

            var minLen = digits == 0 ? 1 : digits + 2;
            var decFn = EnsureFormatFunction($"ver-fmt-dec-{formatSpec}", "Real");
            var callTerm = $"({decFn} {recv.Term})";
            // At most a sign, 29 integer digits, the point and the decimals (#272).
            EmitLengthConstraintIfOutsideQuantifier(callTerm, $"format_{formatSpec}", minLen, exact: false, loc, maxLen: 31 + digits);
            result = new SmtTypedTerm($"(str-val {callTerm})", strType);
            return true;
        }

        if (string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(recvType.OriginalDefinition), "System.Guid", StringComparison.Ordinal))
        {
            var fmt = formatSpec ?? "D";
            var len = fmt == "N" ? 32 : fmt == "D" ? 36 : 38;
            if (TryParseIntLiteral(recv.Term, out var gVal) && gVal >= 0 && gVal <= MaxGuidBigInt)
            {
                var text = InvariantText.FormatGuid(gVal, fmt[0]);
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
                    var text = InvariantText.FormatDateOnly((long)dayNum, tag == "iso");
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
                var (tag, len) = formatSpec switch
                {
                    "O" => ("O", 16),
                    "HH:mm:ss" => ("hms", 8),
                    _ => ("hm", 5),
                };
                if (TryParseIntLiteral(recv.Term, out var ticks) &&
                    ticks >= 0 &&
                    ticks <= CalendarArithmetic.TimeOnlyMaxTicks)
                {
                    var text = InvariantText.FormatTimeOnly((long)ticks, formatSpec);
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
                    var text = InvariantText.FormatDateTime((long)ticks, formatSpec)!;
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
                    var text = InvariantText.FormatDateTimeOffset((long)utc, (long)off, formatSpec)!;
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
                    var text = InvariantText.FormatTimeSpan((long)ticks, fmt)!;
                    result = new SmtTypedTerm($"(str-val {ContractExpressionTranslator.EscapeSmtString(text)})", strType);
                    return true;
                }

                var tsFn = EnsureFormatFunction($"ver-fmt-timespan-{fmt}", "Int");
                var callTerm = $"({tsFn} {recv.Term})";
                // At most "-10675199.02:48:05.4775808", 26 chars (#272).
                EmitLengthConstraintIfOutsideQuantifier(callTerm, $"TimeSpan.ToString(\"{fmt}\")", minLen, exact: false, loc, maxLen: 26);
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

    /// <summary>
    /// The length of a formatted value: exactly <paramref name="len"/>, or at least <paramref name="len"/> and at most
    /// <paramref name="maxLen"/>. The upper bound lets a concatenation with the text be proved within the longest string (#272).
    /// </summary>
    private void EmitLengthConstraintIfOutsideQuantifier(string strTerm, string desc, int len, bool exact, Location loc, int maxLen = 0)
    {
        if (_inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            return;
        }

        var op = exact ? "=" : ">=";
        var assertion = $"({op} (str.len {strTerm}) {len.ToString(CultureInfo.InvariantCulture)})";
        if (!exact && maxLen > 0)
        {
            assertion = $"(and {assertion} (<= (str.len {strTerm}) {maxLen.ToString(CultureInfo.InvariantCulture)}))";
        }

        if (_statedFacts.Add(assertion))
        {
            AssumeModelled(assertion, PremiseKind.FormatAxiom, $"{desc} length constraint", loc);
        }
    }

    /// <summary>
    /// A decimal constant term as <see cref="ContractExpressionTranslator.FormatDecimalLiteral"/> writes it (<c>m.0</c> or
    /// <c>(/ m 10^s)</c>, maybe negated) whose value a decimal holds exactly: |m| below 2^96 and s at most 28. Any other
    /// rational (a quotient the model leaves exact, say) is not a decimal the runtime would format, so it is not folded.
    /// </summary>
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

        string numText;
        var scale = 0;
        if (t.StartsWith("(/ ", StringComparison.Ordinal) && t.EndsWith(")", StringComparison.Ordinal))
        {
            var inner = t.Substring(3, t.Length - 4).Trim();
            var sp = inner.IndexOf(' ');
            if (sp <= 0)
            {
                return false;
            }

            numText = inner.Substring(0, sp);
            var den = inner.Substring(sp + 1);
            if (den.Length is < 2 or > 29 || den[0] != '1' || den.Substring(1).Trim('0').Length != 0)
            {
                return false;
            }

            scale = den.Length - 1;
        }
        else
        {
            numText = t.EndsWith(".0", StringComparison.Ordinal) ? t.Substring(0, t.Length - 2) : t;
        }

        if (numText.Length == 0 || !numText.All(c => c is >= '0' and <= '9') ||
            !BigInteger.TryParse(numText, NumberStyles.None, CultureInfo.InvariantCulture, out var mantissa) || mantissa >= BigInteger.One << 96)
        {
            return false;
        }

        var mask = (BigInteger)uint.MaxValue;
        value = new decimal((int)(uint)(mantissa & mask), (int)(uint)((mantissa >> 32) & mask), (int)(uint)((mantissa >> 64) & mask), negative, (byte)scale);
        return true;
    }
}
