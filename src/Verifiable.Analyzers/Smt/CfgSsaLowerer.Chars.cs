using System.Globalization;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// The char classification and invariant casing members (#201). A char is an SMT Int in 0..65535 in every mode.
//
// What the model states, and why it is true on .NET 8 to 11 (probed over all 65536 code units on each runtime):
// - IsAscii*, IsBetween: exact. They are defined by the code unit's value, not by Unicode tables.
// - IsWhiteSpace: exact. The set (U+0009..U+000D, U+0020, U+0085, U+00A0, U+1680, U+2000..U+200A, U+2028, U+2029, U+202F,
//   U+205F, U+3000) is the same on every runtime, and is the set Trim() removes (RegexModel.WhitespaceCharRegex).
// - IsDigit, IsLetter: exact on ASCII ('0'..'9'; 'A'..'Z' and 'a'..'z'). Beyond ASCII they read the runtime's Unicode tables,
//   which change between versions (IsLetter does between .NET 9 and 10), so there they are an unknown function of the char.
// - ToUpperInvariant, ToLowerInvariant: exact on ASCII. Beyond ASCII an unknown function of the char, which can map to ASCII
//   (U+017F to 'S', U+212A to 'k'), so nothing more is stated.

internal sealed partial class CfgSsaLowerer
{
    private const string CharIsDigitDecl = "(declare-fun ver-char-isdigit (Int) Bool)";
    private const string CharIsLetterDecl = "(declare-fun ver-char-isletter (Int) Bool)";
    private const string CharUpperDecl = "(declare-fun ver-char-upper (Int) Int)";
    private const string CharLowerDecl = "(declare-fun ver-char-lower (Int) Int)";

    /// <summary>Adds a declaration once (looked up, not remembered: a quantified assumption that is given up removes its declarations).</summary>
    private void EnsureDeclaration(string declaration)
    {
        if (!_decls.Contains(declaration))
        {
            _decls.Add(declaration);
        }
    }

    internal bool LowerCharIntrinsicMember(BclSite site, out SmtTypedTerm result)
    {
        BclRegistry.Require(site, BclModel.CharIntrinsic);
        result = default!;
        var method = site.Invocation?.TargetMethod;
        if (method is null || !method.IsStatic || site.Arguments.Count != method.Parameters.Length || site.Arguments.Count == 0)
        {
            return false;
        }

        var c = _translator.IntTermForIndex(ShareTerm("char", site.Arguments[0]));
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var charType = _compilation.GetSpecialType(SpecialType.System_Char);
        string? formula = method.Name switch
        {
            "IsAscii" => $"(<= {c} 127)",
            "IsAsciiDigit" => AsciiDigit(c),
            "IsAsciiLetter" => $"(or {AsciiUpper(c)} {AsciiLower(c)})",
            "IsAsciiLetterLower" => AsciiLower(c),
            "IsAsciiLetterUpper" => AsciiUpper(c),
            "IsAsciiLetterOrDigit" => $"(or {AsciiDigit(c)} {AsciiUpper(c)} {AsciiLower(c)})",
            "IsAsciiHexDigit" => $"(or {AsciiDigit(c)} {InRange(c, 'A', 'F')} {InRange(c, 'a', 'f')})",
            "IsAsciiHexDigitLower" => $"(or {AsciiDigit(c)} {InRange(c, 'a', 'f')})",
            "IsAsciiHexDigitUpper" => $"(or {AsciiDigit(c)} {InRange(c, 'A', 'F')})",
            "IsWhiteSpace" => CharIsWhiteSpace(c),
            "IsDigit" => DeclaredThen(CharIsDigitDecl, $"(ite (<= {c} 127) {AsciiDigit(c)} (ver-char-isdigit {c}))"),
            "IsLetter" => DeclaredThen(CharIsLetterDecl, $"(ite (<= {c} 127) (or {AsciiUpper(c)} {AsciiLower(c)}) (ver-char-isletter {c}))"),
            _ => null,
        };
        if (formula is not null)
        {
            result = new SmtTypedTerm(formula, boolType);
            return true;
        }

        switch (method.Name)
        {
            case "IsBetween" when site.Arguments.Count == 3:
            {
                // (uint)(c - min) <= (uint)(max - min): with max < min it is c >= min || c <= max, as the runtime computes it.
                var lo = _translator.IntTermForIndex(site.Arguments[1]);
                var hi = _translator.IntTermForIndex(site.Arguments[2]);
                result = new SmtTypedTerm($"(<= (mod (- {c} {lo}) 4294967296) (mod (- {hi} {lo}) 4294967296))", boolType);
                return true;
            }

            case "ToUpperInvariant":
                EnsureDeclaration(CharUpperDecl);
                result = new SmtTypedTerm($"(ite (<= {c} 127) (ite {AsciiLower(c)} (- {c} 32) {c}) {AsAChar("(ver-char-upper " + c + ")")})", charType);
                return true;

            case "ToLowerInvariant":
                EnsureDeclaration(CharLowerDecl);
                result = new SmtTypedTerm($"(ite (<= {c} 127) (ite {AsciiUpper(c)} (+ {c} 32) {c}) {AsAChar("(ver-char-lower " + c + ")")})", charType);
                return true;
        }

        return false;
    }

    private string DeclaredThen(string declaration, string formula)
    {
        EnsureDeclaration(declaration);
        return formula;
    }

    /// <summary>An unknown function's value as a char: the value where it is one, else 0. The real function returns a char, so it is one of these.</summary>
    private static string AsAChar(string term) => $"(ite (and (<= 0 {term}) (<= {term} 65535)) {term} 0)";

    private static string InRange(string c, char lo, char hi) =>
        $"(and (<= {((int)lo).ToString(CultureInfo.InvariantCulture)} {c}) (<= {c} {((int)hi).ToString(CultureInfo.InvariantCulture)}))";

    private static string AsciiDigit(string c) => InRange(c, '0', '9');

    private static string AsciiUpper(string c) => InRange(c, 'A', 'Z');

    private static string AsciiLower(string c) => InRange(c, 'a', 'z');

    /// <summary><c>char.IsWhiteSpace</c>: the same set on .NET 8 to 11 (see the file's comment), the set of <c>RegexModel.WhitespaceCharRegex</c>.</summary>
    internal static string CharIsWhiteSpace(string c) =>
        $"(or (and (<= 9 {c}) (<= {c} 13)) (= {c} 32) (= {c} 133) (= {c} 160) (= {c} 5760) (and (<= 8192 {c}) (<= {c} 8202)) " +
        $"(= {c} 8232) (= {c} 8233) (= {c} 8239) (= {c} 8287) (= {c} 12288))";
}
