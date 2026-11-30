using System;

namespace Verifiable.Analyzers.Bcl;

internal static partial class BclManifest
{
    // Strings and Regex
    private static BclEntry[] Area3() => Area("Strings and Regex",
    [
        E("M:System.Char.ToString", BclModel.StringIntrinsic),
        E("M:System.String.Contains(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.Contains('a');")]),
        E("M:System.String.Contains(System.Char,System.StringComparison)", BclModel.StringIntrinsic, gate: "the StringComparison argument must be the constant StringComparison.Ordinal", throws: [T(Nre, Pre, "string s = null!; _ = s.Contains('a', StringComparison.Ordinal);")]),
        E("M:System.String.Contains(System.String)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.Contains(\"a\");"),
            T(Ane, Pre, "string a = null!; _ = \"x\".Contains(a);")]),
        E("M:System.String.Contains(System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: "the StringComparison argument must be the constant StringComparison.Ordinal", throws: [
            T(Nre, Pre, "string s = null!; _ = s.Contains(\"a\", StringComparison.Ordinal);"),
            T(Ane, Pre, "string a = null!; _ = \"x\".Contains(a, StringComparison.Ordinal);")]),
        E("M:System.String.EndsWith(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.EndsWith('a');")]),
        E("M:System.String.EndsWith(System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: "the StringComparison argument must be the constant StringComparison.Ordinal", throws: [
            T(Nre, Pre, "string s = null!; _ = s.EndsWith(\"a\", StringComparison.Ordinal);"),
            T(Ane, Pre, "string a = null!; _ = \"x\".EndsWith(a, StringComparison.Ordinal);")]),
        E("M:System.String.Equals(System.String)", BclModel.StructEquality, throws: [T(Nre, Pre, "string s = null!; _ = s.Equals(\"a\");")]),
        E("M:System.String.IsNullOrEmpty(System.String)", BclModel.StringIntrinsic),
        E("M:System.String.IsNullOrWhiteSpace(System.String)", BclModel.StringIntrinsic),
        E("M:System.String.StartsWith(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.StartsWith('a');")]),
        E("M:System.String.StartsWith(System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: "the StringComparison argument must be the constant StringComparison.Ordinal", throws: [
            T(Nre, Pre, "string s = null!; _ = s.StartsWith(\"a\", StringComparison.Ordinal);"),
            T(Ane, Pre, "string a = null!; _ = \"x\".StartsWith(a, StringComparison.Ordinal);")]),
        E("M:System.String.Trim", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.Trim();")]),
        E("P:System.String.Length", BclModel.StringLength, throws: [T(Nre, Pre, "string s = null!; _ = s.Length;")]),
        E("M:System.String.op_Equality(System.String,System.String)", BclModel.StringEquality),
        E("M:System.String.op_Inequality(System.String,System.String)", BclModel.StringEquality),
        E("M:System.String.op_Implicit(System.String)~System.ReadOnlySpan{System.Char}", BclModel.StringConversion),
        E("M:System.Text.RegularExpressions.Regex.IsMatch(System.String,System.String)", BclModel.RegexIsMatch, gate: "the pattern (and options) must be constants the regex model supports", throws: [
            T(Ane, Pre, "string s = null!; _ = Regex.IsMatch(s, \"a\");"),
            T(Ae, Gated, "_ = Regex.IsMatch(\"a\", \"(\");")]),
        E("M:System.Text.RegularExpressions.Regex.IsMatch(System.String,System.String,System.Text.RegularExpressions.RegexOptions)", BclModel.RegexIsMatch, gate: "the pattern (and options) must be constants the regex model supports", throws: [
            T(Ane, Pre, "string s = null!; _ = Regex.IsMatch(s, \"a\", RegexOptions.None);"),
            T(Ae, Gated, "_ = Regex.IsMatch(\"a\", \"(\", RegexOptions.None);"),
            T(Aoore, Gated, "_ = Regex.IsMatch(\"a\", \"a\", (RegexOptions)(-1));")]),
        E("M:System.Text.RegularExpressions.Regex.IsMatch(System.ReadOnlySpan{System.Char},System.String)", BclModel.RegexIsMatch, gate: "the pattern (and options) must be constants the regex model supports", throws: [
            T(Ae, Gated, "_ = Regex.IsMatch(\"a\".AsSpan(), \"(\");")]),
        E("M:System.Text.RegularExpressions.Regex.IsMatch(System.ReadOnlySpan{System.Char},System.String,System.Text.RegularExpressions.RegexOptions)", BclModel.RegexIsMatch, gate: "the pattern (and options) must be constants the regex model supports", throws: [
            T(Ae, Gated, "_ = Regex.IsMatch(\"a\".AsSpan(), \"(\", RegexOptions.None);"),
            T(Aoore, Gated, "_ = Regex.IsMatch(\"a\".AsSpan(), \"a\", (RegexOptions)(-1));")]),
        E("M:System.Text.RegularExpressions.Regex.IsMatch(System.String)", BclModel.RegexIsMatch, gate: "the receiver must be a [GeneratedRegex] method or property, or a static readonly field, with a pattern the regex model supports", throws: [
            T(Ane, Pre, "string s = null!; _ = new Regex(\"a\").IsMatch(s);")]),
        E("M:System.String.Join(System.String,System.String[])", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            T(Ane, Gated, "string[] v = null!; _ = string.Join(\",\", v);")]),
        E("M:System.String.Join(System.String,System.ReadOnlySpan{System.String})", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))"),
        E("M:System.String.Join(System.String,System.Collections.Generic.IEnumerable{System.String})", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            T(Ane, Gated, "IEnumerable<string> v = null!; _ = string.Join(\",\", v);")]),
        E("M:System.String.Join(System.Char,System.String[])", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            T(Ane, Gated, "string[] v = null!; _ = string.Join(',', v);")]),
        E("M:System.String.Join(System.Char,System.ReadOnlySpan{System.String})", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))"),
    ]);
}
