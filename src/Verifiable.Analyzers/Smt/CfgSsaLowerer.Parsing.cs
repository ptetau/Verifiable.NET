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
// - decimal, DateOnly, TimeOnly, DateTime, DateTimeOffset, TimeSpan, and Guid: a constant text in a narrow form is folded by
//   InvariantText's own parser (never the analyzer host's, whose runtime may not be the program's); any other text gets only
//   what .NET 8 to 11 agree on: success needs a non-empty text, failure gives default, and the value is in range.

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
            AssumeModelled($"(=> {ok.Term} (and (= {raw} (str.++ {pre} {core} {suf})) (str.in_re {pre} {pad}) (str.in_re {suf} {pad}) (str.in_re {core} (re.union {trueWord} {falseWord}))))",
                PremiseKind.StringAxiom, "bool.TryParse specification", site.Location);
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
            AssumeModelled(
                $"(=> {match.Term} (and (= {raw} (str.++ {lead} {sign} {digits} {trail})) (str.in_re {lead} {white}) (str.in_re {sign} {ParseSign}) " +
                $"(str.in_re {digits} {ParseDigits}) (str.in_re {trail} (re.++ {white} {ParseNuls}))))",
                PremiseKind.StringAxiom, $"{outType.Name}.TryParse specification", site.Location);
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
            AssumeModelled($"(and (<= (- {decMax}) {valName}) (<= {valName} {decMax}))", PremiseKind.DecimalRange, "parsed decimal range", loc);
        }
        else if (isGuid)
        {
            AssumeModelled($"(and (<= 0 {valName}) (<= {valName} {CalendarArithmetic.FormatBigInt(MaxGuidBigInt)}))", PremiseKind.GuidRange, "parsed Guid range", loc);
        }
        else
        {
            EmitTypeAssumptionsCore(valTerm, loc);
        }

        AssumeModelled(
            $"(=> {okName} (and (not (= {text.Term} str-null)) (> (str.len (str-text {text.Term})) 0)))",
            PremiseKind.ParseAxiom, $"{outType.Name}.{inv.TargetMethod.Name} non-empty input requirement", loc);
        AssumeModelled(
            $"(=> (not {okName}) (= {valName} {defaultTerm}))",
            PremiseKind.ParseAxiom, $"{outType.Name}.{inv.TargetMethod.Name} failure sets default", loc);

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

        if (string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(outType.OriginalDefinition), "System.Guid", StringComparison.Ordinal))
        {
            defaultTerm = "0";
            isGuid = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// A TryParse on a constant text: folded to its result only when <see cref="InvariantText"/> knows it on every runtime
    /// (never by asking the analyzer host's own parser, which may be another runtime than the program's). Otherwise false,
    /// and the caller uses the symbolic model.
    /// </summary>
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

        var isExact = inv.TargetMethod.Name == "TryParseExact";
        string? exactFmt = null;
        if (isExact && !TryGetConstantStringArg(inv, 1, out exactFmt))
        {
            return false;
        }

        var isGuid = string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(outType.OriginalDefinition), "System.Guid", StringComparison.Ordinal);
        var cal = CalendarArithmetic.Classify(outType);
        if (outType.SpecialType != SpecialType.System_Decimal && !isGuid && cal == CalendarTypeKind.None)
        {
            return false;
        }

        InvariantText.ParseFold fold;
        string valueTerm;
        if (text is null)
        {
            fold = InvariantText.ParseFold.Fails;
            valueTerm = string.Empty;
        }
        else if (outType.SpecialType == SpecialType.System_Decimal)
        {
            // The gate admits only NumberStyles.Number (the default) and NumberStyles.Integer.
            var allowPoint = true;
            foreach (var arg in inv.Arguments.Where(a =>
                         string.Equals(Verifiable.Shared.CheckedCodeRules.FrameworkName(a.Parameter?.Type), "System.Globalization.NumberStyles", StringComparison.Ordinal)))
            {
                if (!TryGetConstantInt(arg.Value, out var styleInt) || styleInt is not ((int)NumberStyles.Number or (int)NumberStyles.Integer))
                {
                    return false;
                }

                allowPoint = styleInt == (int)NumberStyles.Number;
            }

            fold = InvariantText.FoldDecimal(text, allowPoint, out var decValue);
            valueTerm = ContractExpressionTranslator.FormatDecimalLiteral(decValue);
            if (fold == InvariantText.ParseFold.Parses)
            {
                RecordDecimalLiteralShape(valueTerm, decValue);
            }
        }
        else if (isGuid)
        {
            fold = InvariantText.FoldGuid(text, exactFmt, out var gInt);
            valueTerm = CalendarArithmetic.FormatBigInt(gInt);
        }
        else
        {
            switch (cal)
            {
                case CalendarTypeKind.DateOnly:
                    fold = InvariantText.FoldDateOnly(text, exactFmt, out var dayNum);
                    valueTerm = dayNum.ToString(CultureInfo.InvariantCulture);
                    break;
                case CalendarTypeKind.TimeOnly:
                    fold = InvariantText.FoldTimeOnly(text, exactFmt, out var todTicks);
                    valueTerm = CalendarArithmetic.FormatLongInt(todTicks);
                    break;
                case CalendarTypeKind.DateTime:
                    fold = InvariantText.FoldDateTime(text, exactFmt, out var dtTicks);
                    valueTerm = CalendarArithmetic.FormatLongInt(dtTicks);
                    break;
                case CalendarTypeKind.DateTimeOffset when exactFmt is not null:
                    fold = InvariantText.FoldDateTimeOffset(text, exactFmt, out var utc, out var off);
                    valueTerm = $"(mk-VerDateTimeOffset {CalendarArithmetic.FormatLongInt(utc)} {CalendarArithmetic.FormatLongInt(off)})";
                    break;
                case CalendarTypeKind.TimeSpan:
                    fold = InvariantText.FoldTimeSpan(text, exactFmt, out var tsTicks);
                    valueTerm = CalendarArithmetic.FormatLongInt(tsTicks);
                    break;
                default:
                    return false;
            }
        }

        if (fold == InvariantText.ParseFold.Unknown || !TryGetDefaultParseTerm(outType, out var defaultTerm, out _, out _))
        {
            return false;
        }

        var parses = fold == InvariantText.ParseFold.Parses;
        BindOutArgument(inv, outOrdinal, new SmtTypedTerm(parses ? valueTerm : defaultTerm, outType), env);
        result = new SmtTypedTerm(parses ? "true" : "false", boolType);
        return true;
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
