using System;
using System.Globalization;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// TryParse and TryParseExact with the invariant culture and an out local (#201, #227). Each is a total function: it never
// throws, returns whether the text parsed, and binds the out local to the parsed value or to default(T) when it did not parse.
// - bool and integral types (byte, sbyte, short, ushort, int, uint, long, ulong) use exact regex + str.to_int models.
// - decimal, DateOnly, TimeOnly, DateTime, DateTimeOffset, TimeSpan, and Guid compute exact constants where safe across runtimes
//   (no ambient clock/local-timezone dependence) and return sound domain-constrained symbolic values otherwise.

internal sealed partial class CfgSsaLowerer
{
    private const string ParseWhite = "(re.union (re.range \"\\u{9}\" \"\\u{d}\") (str.to_re \" \"))";
    private const string ParseSign = "(re.opt (re.union (str.to_re \"+\") (str.to_re \"-\")))";
    private const string ParseDigits = "(re.+ (re.range \"0\" \"9\"))";
    private const string ParseNuls = "(re.* (str.to_re \"\\u{0}\"))";

    private static readonly BigInteger MaxGuidBigInt = (BigInteger.One << 128) - 1;

    internal bool LowerInvariantParseMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.InvariantParse);
        result = default!;
        if (site.Invocation is not { } inv ||
            (inv.TargetMethod.Name is not ("TryParse" or "TryParseExact")) ||
            site.Env is null)
        {
            return false;
        }

        if (!BclTrust.GateHolds(site.Entry!, inv))
        {
            return false;
        }

        var method = inv.TargetMethod;
        var syntax = inv.Syntax.ToString();
        if (!site.EmitObligations || _inQuantifierDepth > 0 || _inSpecQuantifierDepth > 0 || _assertionBinders.Count > 0)
        {
            throw new ContractLoweringException($"'{syntax}' binds an out variable, which is not supported inside a specification or quantifier.");
        }

        var outOrdinal = method.Parameters.Length - 1;
        var outType = method.Parameters[outOrdinal].Type;
        var textOp = GetOrderedArgOp(inv, 0);
        var constant = SkipConversionOperations(textOp).ConstantValue;
        if (constant.HasValue && (constant.Value is null || constant.Value is string))
        {
            // A constant text: if the grammar is deterministic and identical across runtimes, fold to a constant.
            if (TryLowerConstantParse(inv, outOrdinal, outType, constant.Value as string, site.Env, out result))
            {
                return true;
            }
        }

        var text = ShareTerm("parse_in", _translator.UnwrapRefinedIfApplicable(LowerExpression(textOp, site.Gamma, site.Env, site.EmitObligations, site.InlineDepth)));
        var raw = $"(str-text {text.Term})";
        var notNull = $"(not (= {text.Term} str-null))";
        var id = ++_ssaCounter;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        if (outType.SpecialType == SpecialType.System_Boolean)
        {
            EnsureWhitespaceRegexDeclared();
            var pad = "(re.* (re.union ver-ws-char (str.to_re \"\\u{0}\")))";
            var trueWord = "(re.++ (re.union (str.to_re \"t\") (str.to_re \"T\")) (re.union (str.to_re \"r\") (str.to_re \"R\")) (re.union (str.to_re \"u\") (str.to_re \"U\")) (re.union (str.to_re \"e\") (str.to_re \"E\")))";
            var falseWord = "(re.++ (re.union (str.to_re \"f\") (str.to_re \"F\")) (re.union (str.to_re \"a\") (str.to_re \"A\")) (re.union (str.to_re \"l\") (str.to_re \"L\")) (re.union (str.to_re \"s\") (str.to_re \"S\")) (re.union (str.to_re \"e\") (str.to_re \"E\")))";
            var pre = $"parse_pre_{id}";
            var core = $"parse_core_{id}";
            var suf = $"parse_suf_{id}";
            _decls.Add($"(declare-const {pre} String)");
            _decls.Add($"(declare-const {core} String)");
            _decls.Add($"(declare-const {suf} String)");
            var matches = $"(and {notNull} (str.in_re {raw} (re.++ {pad} (re.union {trueWord} {falseWord}) {pad})))";
            var ok = BindSsaValue("parsed_ok", new SmtTypedTerm(matches, boolType));
            AddAssertion($"(=> {ok.Term} (and (= {raw} (str.++ {pre} {core} {suf})) (str.in_re {pre} {pad}) (str.in_re {suf} {pad}) (str.in_re {core} (re.union {trueWord} {falseWord}))))",
                "StringAxiom", "bool.TryParse specification", site.Location);
            BindOutArgument(inv, outOrdinal, BindSsaValue("parsed", new SmtTypedTerm($"(and {ok.Term} (str.in_re {core} {trueWord}))", outType)), site.Env);
            result = ok;
            return true;
        }

        if (TryGetIntegralBounds(outType, out var min, out var max, out var bits, out _) && outType.TypeKind != TypeKind.Enum)
        {
            var lead = $"parse_lead_{id}";
            var sign = $"parse_sign_{id}";
            var digits = $"parse_digits_{id}";
            var trail = $"parse_trail_{id}";
            foreach (var name in new[] { lead, sign, digits, trail })
            {
                _decls.Add($"(declare-const {name} String)");
            }

            var white = $"(re.* {ParseWhite})";
            var grammar = $"(re.++ {white} {ParseSign} {ParseDigits} {white} {ParseNuls})";
            var match = BindSsaValue("parse_match", new SmtTypedTerm($"(and {notNull} (str.in_re {raw} {grammar}))", boolType));
            AddAssertion(
                $"(=> {match.Term} (and (= {raw} (str.++ {lead} {sign} {digits} {trail})) (str.in_re {lead} {white}) (str.in_re {sign} {ParseSign}) " +
                $"(str.in_re {digits} {ParseDigits}) (str.in_re {trail} (re.++ {white} {ParseNuls}))))",
                "StringAxiom", $"{outType.Name}.TryParse specification", site.Location);
            var value = $"(ite (= {sign} \"-\") (- (str.to_int {digits})) (str.to_int {digits}))";
            var minText = CalendarArithmetic.FormatBigInt(min);
            var maxText = CalendarArithmetic.FormatBigInt(max);
            var parsedOk = BindSsaValue("parsed_ok", new SmtTypedTerm($"(and {match.Term} (<= {minText} {value}) (<= {value} {maxText}))", boolType));
            var parsed = $"(ite {parsedOk.Term} {value} 0)";
            var sort = _types.GetSort(outType);
            var typed = sort is "(_ BitVec 32)" or "(_ BitVec 64)" ? ToBitVec(parsed, bits, min, max) : parsed;
            BindOutArgument(inv, outOrdinal, BindSsaValue("parsed", new SmtTypedTerm(typed, outType)), site.Env);
            result = parsedOk;
            return true;
        }

        return LowerSymbolicBusinessParse(inv, outOrdinal, outType, text, id, site.Location, site.Env, out result);
    }

    private bool LowerSymbolicBusinessParse(
        IInvocationOperation inv,
        int outOrdinal,
        ITypeSymbol outType,
        SmtTypedTerm text,
        int id,
        Location loc,
        BlockEnv env,
        out SmtTypedTerm result)
    {
        result = default!;
        if (!TryGetDefaultParseTerm(outType, out var defaultTerm, out var isDecimal, out var isGuid))
        {
            return false;
        }

        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var okName = $"parse_ok_{id}";
        var valName = $"parse_val_{id}";
        var sort = _types.GetSort(outType);
        _decls.Add($"(declare-const {okName} Bool)");
        _decls.Add($"(declare-const {valName} {sort})");

        var okTerm = new SmtTypedTerm(okName, boolType);
        var valTerm = new SmtTypedTerm(valName, outType);

        if (isDecimal)
        {
            var decMax = ContractExpressionTranslator.FormatDecimalLiteral(decimal.MaxValue);
            AddAssertion($"(and (<= (- {decMax}) {valName}) (<= {valName} {decMax}))", "DecimalRange", "parsed decimal range", loc);
        }
        else if (isGuid)
        {
            AddAssertion($"(and (<= 0 {valName}) (<= {valName} {CalendarArithmetic.FormatBigInt(MaxGuidBigInt)}))", "GuidRange", "parsed Guid range", loc);
        }
        else
        {
            EmitTypeAssumptionsCore(valTerm, loc);
        }

        AddAssertion(
            $"(=> {okName} (and (not (= {text.Term} str-null)) (> (str.len (str-text {text.Term})) 0)))",
            "ParseAxiom", $"{outType.Name}.{inv.TargetMethod.Name} non-empty input requirement", loc);
        AddAssertion(
            $"(=> (not {okName}) (= {valName} {defaultTerm}))",
            "ParseAxiom", $"{outType.Name}.{inv.TargetMethod.Name} failure sets default", loc);

        BindOutArgument(inv, outOrdinal, valTerm, env);
        result = okTerm;
        return true;
    }

    private static bool TryGetDefaultParseTerm(ITypeSymbol outType, out string defaultTerm, out bool isDecimal, out bool isGuid)
    {
        defaultTerm = "0";
        isDecimal = false;
        isGuid = false;

        if (outType.SpecialType == SpecialType.System_Decimal)
        {
            defaultTerm = "0.0";
            isDecimal = true;
            return true;
        }

        var cal = CalendarArithmetic.Classify(outType);
        if (cal == CalendarTypeKind.DateTimeOffset)
        {
            defaultTerm = "(mk-VerDateTimeOffset 0 0)";
            return true;
        }

        if (cal != CalendarTypeKind.None)
        {
            defaultTerm = "0";
            return true;
        }

        if (outType.OriginalDefinition.ToDisplayString() == "System.Guid")
        {
            defaultTerm = "0";
            isGuid = true;
            return true;
        }

        return false;
    }

    private bool TryLowerConstantParse(
        IInvocationOperation inv,
        int outOrdinal,
        ITypeSymbol outType,
        string? text,
        BlockEnv env,
        out SmtTypedTerm result)
    {
        result = default!;
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);

        if (outType.SpecialType == SpecialType.System_Boolean)
        {
            var parsed = text is null ? null : ParseInvariantBool(text);
            BindOutArgument(inv, outOrdinal, new SmtTypedTerm(parsed == true ? "true" : "false", outType), env);
            result = new SmtTypedTerm(parsed is null ? "false" : "true", boolType);
            return true;
        }

        if (TryGetIntegralBounds(outType, out var min, out var max, out var bits, out _) && outType.TypeKind != TypeKind.Enum)
        {
            var ok = text is not null && TryParseInvariantInteger(text, out var value) && value >= min && value <= max;
            var numeral = ok ? CalendarArithmetic.FormatBigInt(value) : "0";
            var sort = _types.GetSort(outType);
            BindOutArgument(inv, outOrdinal, new SmtTypedTerm(sort is "(_ BitVec 32)" or "(_ BitVec 64)" ? ToBitVec(numeral, bits, min, max) : numeral, outType), env);
            result = new SmtTypedTerm(ok ? "true" : "false", boolType);
            return true;
        }

        if (outType.SpecialType == SpecialType.System_Decimal)
        {
            var styles = NumberStyles.Number;
            foreach (var arg in inv.Arguments)
            {
                if (arg.Parameter?.Type.ToDisplayString() == "System.Globalization.NumberStyles" &&
                    TryGetConstantInt(arg.Value, out var styleInt))
                {
                    styles = (NumberStyles)styleInt;
                }
            }

            decimal decValue = 0m;
            var ok = text is not null && decimal.TryParse(text, styles, CultureInfo.InvariantCulture, out decValue);
            var decTerm = ok ? ContractExpressionTranslator.FormatDecimalLiteral(decValue) : "0.0";
            if (ok)
            {
                RecordDecimalLiteralShape(decTerm, decValue);
            }
            BindOutArgument(inv, outOrdinal, new SmtTypedTerm(decTerm, outType), env);
            result = new SmtTypedTerm(ok ? "true" : "false", boolType);
            return true;
        }

        if (outType.OriginalDefinition.ToDisplayString() == "System.Guid")
        {
            bool ok;
            Guid gVal = Guid.Empty;
            if (inv.TargetMethod.Name == "TryParseExact" &&
                TryGetConstantStringArg(inv, 1, out var fmt))
            {
                ok = text is not null && Guid.TryParseExact(text, fmt, out gVal);
            }
            else
            {
                ok = text is not null && Guid.TryParse(text, out gVal);
            }

            var gInt = ok ? GuidToBigInt(gVal) : BigInteger.Zero;
            BindOutArgument(inv, outOrdinal, new SmtTypedTerm(CalendarArithmetic.FormatBigInt(gInt), outType), env);
            result = new SmtTypedTerm(ok ? "true" : "false", boolType);
            return true;
        }

        var cal = CalendarArithmetic.Classify(outType);
        if (cal == CalendarTypeKind.None)
        {
            return false;
        }

        if (text is null)
        {
            var defTerm = cal == CalendarTypeKind.DateTimeOffset ? "(mk-VerDateTimeOffset 0 0)" : "0";
            BindOutArgument(inv, outOrdinal, new SmtTypedTerm(defTerm, outType), env);
            result = new SmtTypedTerm("false", boolType);
            return true;
        }

        var isExact = inv.TargetMethod.Name == "TryParseExact";
        string? exactFmt = null;
        if (isExact && !TryGetConstantStringArg(inv, 1, out exactFmt))
        {
            return false;
        }

        switch (cal)
        {
            case CalendarTypeKind.DateOnly:
            {
                if (isExact)
                {
                    var clrFmt = exactFmt switch
                    {
                        "O" or "o" => "yyyy-MM-dd",
                        "d" => "MM/dd/yyyy",
                        _ => exactFmt!,
                    };
                    var ok = DateTime.TryParseExact(text, clrFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt);
                    var dayNum = ok ? dt.Date.Ticks / CalendarArithmetic.TicksPerDay : 0L;
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(dayNum.ToString(CultureInfo.InvariantCulture), outType), env);
                    result = new SmtTypedTerm(ok ? "true" : "false", boolType);
                    return true;
                }

                // netstandard2.0 lacks System.DateOnly: fold unambiguous ISO/invariant date strings or guaranteed failures,
                // and leave any ambiguous constant (e.g., date+time separator differences) to the symbolic model.
                if (DateTime.TryParseExact(text, ["yyyy-MM-dd", "MM/dd/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dtExact))
                {
                    var dayNum = dtExact.Date.Ticks / CalendarArithmetic.TicksPerDay;
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(dayNum.ToString(CultureInfo.InvariantCulture), outType), env);
                    result = new SmtTypedTerm("true", boolType);
                    return true;
                }

                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                {
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm("0", outType), env);
                    result = new SmtTypedTerm("false", boolType);
                    return true;
                }

                return false;
            }

            case CalendarTypeKind.TimeOnly:
            {
                if (isExact)
                {
                    var clrFmt = exactFmt switch
                    {
                        "O" or "o" => "HH:mm:ss.fffffff",
                        "T" => "HH:mm:ss",
                        "t" => "HH:mm",
                        _ => exactFmt!,
                    };
                    var ok = DateTime.TryParseExact(text, clrFmt, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var dt);
                    var ticks = ok ? dt.TimeOfDay.Ticks : 0L;
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(CalendarArithmetic.FormatLongInt(ticks), outType), env);
                    result = new SmtTypedTerm(ok ? "true" : "false", boolType);
                    return true;
                }

                if (DateTime.TryParseExact(text, ["HH:mm:ss", "HH:mm", "H:mm:ss", "H:mm", "HH:mm:ss.fffffff"], CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var dtTime))
                {
                    var ticks = dtTime.TimeOfDay.Ticks;
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(CalendarArithmetic.FormatLongInt(ticks), outType), env);
                    result = new SmtTypedTerm("true", boolType);
                    return true;
                }

                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                {
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm("0", outType), env);
                    result = new SmtTypedTerm("false", boolType);
                    return true;
                }

                return false;
            }

            case CalendarTypeKind.DateTime:
            {
                if (isExact)
                {
                    var ok = DateTime.TryParseExact(text, exactFmt!, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt);
                    var ticks = ok ? dt.Ticks : 0L;
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(CalendarArithmetic.FormatLongInt(ticks), outType), env);
                    result = new SmtTypedTerm(ok ? "true" : "false", boolType);
                    return true;
                }

                if (DateTime.TryParseExact(text, ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "MM/dd/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dtFull))
                {
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(CalendarArithmetic.FormatLongInt(dtFull.Ticks), outType), env);
                    result = new SmtTypedTerm("true", boolType);
                    return true;
                }

                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _))
                {
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm("0", outType), env);
                    result = new SmtTypedTerm("false", boolType);
                    return true;
                }

                return false;
            }

            case CalendarTypeKind.DateTimeOffset:
            {
                if (isExact)
                {
                    var ok = DateTimeOffset.TryParseExact(text, exactFmt!, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto);
                    var dtoTerm = ok
                        ? $"(mk-VerDateTimeOffset {CalendarArithmetic.FormatLongInt(dto.UtcTicks)} {CalendarArithmetic.FormatLongInt(dto.Offset.Ticks)})"
                        : "(mk-VerDateTimeOffset 0 0)";
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm(dtoTerm, outType), env);
                    result = new SmtTypedTerm(ok ? "true" : "false", boolType);
                    return true;
                }

                if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _))
                {
                    BindOutArgument(inv, outOrdinal, new SmtTypedTerm("(mk-VerDateTimeOffset 0 0)", outType), env);
                    result = new SmtTypedTerm("false", boolType);
                    return true;
                }

                return false;
            }

            case CalendarTypeKind.TimeSpan:
            {
                bool ok;
                TimeSpan ts;
                if (isExact)
                {
                    var style = TimeSpanStyles.None;
                    foreach (var arg in inv.Arguments)
                    {
                        if (arg.Parameter?.Type.ToDisplayString() == "System.Globalization.TimeSpanStyles" &&
                            TryGetConstantInt(arg.Value, out var sInt))
                        {
                            style = (TimeSpanStyles)sInt;
                        }
                    }

                    ok = TimeSpan.TryParseExact(text, exactFmt!, CultureInfo.InvariantCulture, style, out ts);
                }
                else
                {
                    ok = TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out ts);
                }

                var ticks = ok ? ts.Ticks : 0L;
                BindOutArgument(inv, outOrdinal, new SmtTypedTerm(CalendarArithmetic.FormatLongInt(ticks), outType), env);
                result = new SmtTypedTerm(ok ? "true" : "false", boolType);
                return true;
            }

            default:
                return false;
        }
    }

    internal static BigInteger GuidToBigInt(Guid guid)
    {
        var bytes = guid.ToByteArray();
        BigInteger v = bytes[3];
        v = (v << 8) | bytes[2];
        v = (v << 8) | bytes[1];
        v = (v << 8) | bytes[0];
        v = (v << 8) | bytes[5];
        v = (v << 8) | bytes[4];
        v = (v << 8) | bytes[7];
        v = (v << 8) | bytes[6];
        for (var i = 8; i < 16; i++)
        {
            v = (v << 8) | bytes[i];
        }

        return v;
    }

    internal static Guid BigIntToGuid(BigInteger value)
    {
        var bytes = new byte[16];
        var v = value;
        for (var i = 15; i >= 8; i--)
        {
            bytes[i] = (byte)(v & 0xFF);
            v >>= 8;
        }

        bytes[6] = (byte)(v & 0xFF); v >>= 8;
        bytes[7] = (byte)(v & 0xFF); v >>= 8;
        bytes[4] = (byte)(v & 0xFF); v >>= 8;
        bytes[5] = (byte)(v & 0xFF); v >>= 8;
        bytes[0] = (byte)(v & 0xFF); v >>= 8;
        bytes[1] = (byte)(v & 0xFF); v >>= 8;
        bytes[2] = (byte)(v & 0xFF); v >>= 8;
        bytes[3] = (byte)(v & 0xFF);
        return new Guid(bytes);
    }

    private static bool TryGetConstantStringArg(IInvocationOperation inv, int ordinal, out string value)
    {
        value = string.Empty;
        if (ordinal >= inv.Arguments.Length) return false;
        var op = GetOrderedArgOp(inv, ordinal);
        var constant = SkipConversionOperations(op).ConstantValue;
        if (constant is { HasValue: true, Value: string s })
        {
            value = s;
            return true;
        }

        return false;
    }

    private static IOperation SkipConversionOperations(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static bool IsParseWhite(char c) => c is >= '\t' and <= '\r' or ' ';

    /// <summary>The integer grammar of the file's comment, run on a constant: the value of the digits with their sign, or false.</summary>
    internal static bool TryParseInvariantInteger(string text, out BigInteger value)
    {
        value = BigInteger.Zero;
        var i = 0;
        while (i < text.Length && IsParseWhite(text[i])) i++;
        var negative = false;
        if (i < text.Length && text[i] is '+' or '-')
        {
            negative = text[i] == '-';
            i++;
        }

        var digitsStart = i;
        while (i < text.Length && text[i] is >= '0' and <= '9')
        {
            value = value * 10 + (text[i] - '0');
            i++;
        }

        if (i == digitsStart) return false;
        while (i < text.Length && IsParseWhite(text[i])) i++;
        while (i < text.Length && text[i] == '\0') i++;
        if (i != text.Length) return false;
        if (negative) value = -value;
        return true;
    }

    /// <summary>bool.TryParse on a constant: "true" or "false" in any ASCII case, with char.IsWhiteSpace chars and NUL around it; null if it fails.</summary>
    internal static bool? ParseInvariantBool(string text)
    {
        var start = 0;
        var end = text.Length;
        bool Pad(char c) => c == '\0' || IsUnicodeWhiteSpace(c);
        while (start < end && Pad(text[start])) start++;
        while (end > start && Pad(text[end - 1])) end--;
        var core = text.Substring(start, end - start);
        if (AsciiEqualsIgnoreCase(core, "true")) return true;
        if (AsciiEqualsIgnoreCase(core, "false")) return false;
        return null;
    }

    private static bool AsciiEqualsIgnoreCase(string text, string lower)
    {
        if (text.Length != lower.Length) return false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != lower[i] && c != (char)(lower[i] - 32)) return false;
        }

        return true;
    }

    /// <summary><c>char.IsWhiteSpace</c>: the set the model states (the same on .NET 8 to 11), not the analyzer host's.</summary>
    internal static bool IsUnicodeWhiteSpace(char c) =>
        c is >= '\t' and <= '\r' or ' ' or '\u0085' or '\u00a0' or '\u1680' or >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000';
}
