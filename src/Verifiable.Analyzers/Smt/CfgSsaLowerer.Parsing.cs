using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// TryParse with the invariant culture and an out local (#201). Each is a total function: it never throws, returns whether the
// text parsed, and binds the out local to the value, or to 0 (false) when it did not parse. The grammar is exact, as probed on
// .NET 8 to 11 for every code unit in each position:
// - The integers with NumberStyles.Integer (the default of TryParse(string, IFormatProvider, out T)): optional white space
//   (U+0009..U+000D and U+0020 only, not Unicode spaces), an optional sign '+' or '-' (the invariant culture's), one or more
//   ASCII digits, optional white space, then any number of NUL chars (the runtime ignores trailing '\0'). The value must fit the
//   type; "-0" parses as 0, also for the unsigned types. Leading zeros are allowed in any number.
// - bool.TryParse: "true" or "false" in any ASCII case, with any mix of char.IsWhiteSpace chars and NUL around it.
// The value of a digit string is Z3's str.to_int, which is exact. Decimal, double, float, DateOnly, TimeOnly and Guid stay
// refused: their grammars (exponents, "NaN", "Infinity", rounding of long digit strings, date formats) are not modelled.

internal sealed partial class CfgSsaLowerer
{
    private const string ParseWhite = "(re.union (re.range \"\\u{9}\" \"\\u{d}\") (str.to_re \" \"))";
    private const string ParseSign = "(re.opt (re.union (str.to_re \"+\") (str.to_re \"-\")))";
    private const string ParseDigits = "(re.+ (re.range \"0\" \"9\"))";
    private const string ParseNuls = "(re.* (str.to_re \"\\u{0}\"))";

    internal bool LowerInvariantParseMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.InvariantParse);
        result = default!;
        if (site.Invocation is not { } inv || inv.TargetMethod.Name != "TryParse" || site.Env is null)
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
            // A constant text: the grammar is run here (it is the same on every runtime), and the result is a constant.
            return LowerConstantParse(inv, outOrdinal, outType, constant.Value as string, site.Env, out result);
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

        if (!TryGetIntegralBounds(outType, out var min, out var max, out var bits, out _) || outType.TypeKind == TypeKind.Enum)
        {
            return false;
        }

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

    private bool LowerConstantParse(IInvocationOperation inv, int outOrdinal, ITypeSymbol outType, string? text, BlockEnv env, out SmtTypedTerm result)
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

        if (!TryGetIntegralBounds(outType, out var min, out var max, out var bits, out _) || outType.TypeKind == TypeKind.Enum)
        {
            return false;
        }

        var ok = text is not null && TryParseInvariantInteger(text, out var value) && value >= min && value <= max;
        var numeral = ok ? CalendarArithmetic.FormatBigInt(value) : "0";
        var sort = _types.GetSort(outType);
        BindOutArgument(inv, outOrdinal, new SmtTypedTerm(sort is "(_ BitVec 32)" or "(_ BitVec 64)" ? ToBitVec(numeral, bits, min, max) : numeral, outType), env);
        result = new SmtTypedTerm(ok ? "true" : "false", boolType);
        return true;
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
