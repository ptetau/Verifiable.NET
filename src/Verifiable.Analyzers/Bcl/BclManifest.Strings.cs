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
        // #203: the span and the memory of a string. A null string gives the empty one; start and length are checked as for Substring.
        E("M:System.MemoryExtensions.AsSpan(System.String)", BclModel.SpanMember),
        E("M:System.MemoryExtensions.AsSpan(System.String,System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "_ = \"ab\".AsSpan(3);")]),
        E("M:System.MemoryExtensions.AsSpan(System.String,System.Int32,System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "_ = \"ab\".AsSpan(1, 2);")]),
        E("M:System.MemoryExtensions.AsMemory(System.String)", BclModel.SpanMember),
        E("M:System.MemoryExtensions.AsMemory(System.String,System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "_ = \"ab\".AsMemory(3);")]),
        E("M:System.MemoryExtensions.AsMemory(System.String,System.Int32,System.Int32)", BclModel.SpanMember, throws: [
            T(Aoore, Bounds, "_ = \"ab\".AsMemory(1, 2);")]),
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
            T(Ane, Gated, "string[] v = null!; _ = string.Join(\",\", v);"),
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Join(\",\", new[] { s, s, s, s, s, s, s, s });", LongString)]),
        E("M:System.String.Join(System.String,System.ReadOnlySpan{System.String})", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Join(\",\", (ReadOnlySpan<string>)new[] { s, s, s, s, s, s, s, s });", LongString)]),
        E("M:System.String.Join(System.String,System.Collections.Generic.IEnumerable{System.String})", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            T(Ane, Gated, "IEnumerable<string> v = null!; _ = string.Join(\",\", v);"),
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Join(\",\", (IEnumerable<string>)new[] { s, s, s, s, s, s, s, s });", LongString)]),
        E("M:System.String.Join(System.Char,System.String[])", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            T(Ane, Gated, "string[] v = null!; _ = string.Join(',', v);"),
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Join(',', new[] { s, s, s, s, s, s, s, s });", LongString)]),
        E("M:System.String.Join(System.Char,System.ReadOnlySpan{System.String})", BclModel.StringIntrinsic, gate: "the items must be written out at the call (f(a, b), f(new[] { a, b }) or f([a, b]))", throws: [
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Join(',', (ReadOnlySpan<string>)new[] { s, s, s, s, s, s, s, s });", LongString)]),
        // Ordinal string operations (#201)
        E("F:System.String.Empty", BclModel.StringEmpty),
        E("P:System.String.Chars(System.Int32)", BclModel.StringIndexer, throws: [
            T(Nre, Pre, "string s = null!; _ = s[0];"),
            T(Ioor, Bounds, "string s = \"ab\"; _ = s[2];")]),
        E("M:System.String.Substring(System.Int32)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.Substring(0);"),
            T(Aoore, Bounds, "_ = \"ab\".Substring(3);")]),
        E("M:System.String.Substring(System.Int32,System.Int32)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.Substring(0, 0);"),
            T(Aoore, Bounds, "_ = \"ab\".Substring(1, 2);")]),
        E("M:System.String.IndexOf(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.IndexOf('a');")]),
        E("M:System.String.IndexOf(System.Char,System.Int32)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.IndexOf('a', 0);"),
            T(Aoore, Bounds, "_ = \"ab\".IndexOf('a', 3);")]),
        E("M:System.String.IndexOf(System.Char,System.Int32,System.Int32)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.IndexOf('a', 0, 0);"),
            T(Aoore, Bounds, "_ = \"ab\".IndexOf('a', 1, 2);")]),
        E("M:System.String.IndexOf(System.Char,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [T(Nre, Pre, "string s = null!; _ = s.IndexOf('a', StringComparison.Ordinal);")]),
        E("M:System.String.IndexOf(System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [
            T(Nre, Pre, "string s = null!; _ = s.IndexOf(\"a\", StringComparison.Ordinal);"),
            T(Ane, Pre, "string v = null!; _ = \"ab\".IndexOf(v, StringComparison.Ordinal);")]),
        E("M:System.String.IndexOf(System.String,System.Int32,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [
            T(Nre, Pre, "string s = null!; _ = s.IndexOf(\"a\", 0, StringComparison.Ordinal);"),
            T(Ane, Pre, "string v = null!; _ = \"ab\".IndexOf(v, 0, StringComparison.Ordinal);"),
            T(Aoore, Bounds, "_ = \"ab\".IndexOf(\"a\", 3, StringComparison.Ordinal);")]),
        E("M:System.String.IndexOf(System.String,System.Int32,System.Int32,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [
            T(Nre, Pre, "string s = null!; _ = s.IndexOf(\"a\", 0, 0, StringComparison.Ordinal);"),
            T(Ane, Pre, "string v = null!; _ = \"ab\".IndexOf(v, 0, 0, StringComparison.Ordinal);"),
            T(Aoore, Bounds, "_ = \"ab\".IndexOf(\"a\", 1, 2, StringComparison.Ordinal);")]),
        E("M:System.String.LastIndexOf(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.LastIndexOf('a');")]),
        E("M:System.String.LastIndexOf(System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [
            T(Nre, Pre, "string s = null!; _ = s.LastIndexOf(\"a\", StringComparison.Ordinal);"),
            T(Ane, Pre, "string v = null!; _ = \"ab\".LastIndexOf(v, StringComparison.Ordinal);")]),
        E("M:System.String.Equals(System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [T(Nre, Pre, "string s = null!; _ = s.Equals(\"a\", StringComparison.Ordinal);")]),
        E("M:System.String.Equals(System.String,System.String)", BclModel.StringIntrinsic),
        E("M:System.String.Equals(System.String,System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate),
        E("M:System.String.CompareOrdinal(System.String,System.String)", BclModel.StringIntrinsic),
        E("M:System.String.Compare(System.String,System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate),
        E("M:System.String.Replace(System.Char,System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.Replace('a', 'b');")]),
        E("M:System.String.Replace(System.String,System.String)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.Replace(\"a\", \"b\");"),
            T(Ane, Pre, "string v = null!; _ = \"ab\".Replace(v, \"b\");"),
            T(Ae, Pre, "_ = \"ab\".Replace(\"\", \"b\");"),
            TooLarge("var s = \"a\".PadRight(1 << 20, 'a'); _ = s.Replace(\"a\", \"b\".PadRight(1024, 'b'));", LongString)]),
        E("M:System.String.Replace(System.String,System.String,System.StringComparison)", BclModel.StringIntrinsic, gate: BclTrust.OrdinalGate, throws: [
            T(Nre, Pre, "string s = null!; _ = s.Replace(\"a\", \"b\", StringComparison.Ordinal);"),
            T(Ane, Pre, "string v = null!; _ = \"ab\".Replace(v, \"b\", StringComparison.Ordinal);"),
            T(Ae, Pre, "_ = \"ab\".Replace(\"\", \"b\", StringComparison.Ordinal);"),
            TooLarge("var s = \"a\".PadRight(1 << 20, 'a'); _ = s.Replace(\"a\", \"b\".PadRight(1024, 'b'), StringComparison.Ordinal);", LongString)]),
        E("M:System.String.Trim(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.Trim('a');")]),
        E("M:System.String.TrimStart", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.TrimStart();")]),
        E("M:System.String.TrimStart(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.TrimStart('a');")]),
        E("M:System.String.TrimEnd", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.TrimEnd();")]),
        E("M:System.String.TrimEnd(System.Char)", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.TrimEnd('a');")]),
        E("M:System.String.PadLeft(System.Int32)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.PadLeft(1);"),
            T(Aoore, Pre, "_ = \"ab\".PadLeft(-1);"),
            TooLarge("_ = \"ab\".PadLeft(int.MaxValue);")]),
        E("M:System.String.PadLeft(System.Int32,System.Char)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.PadLeft(1, '*');"),
            T(Aoore, Pre, "_ = \"ab\".PadLeft(-1, '*');"),
            TooLarge("_ = \"ab\".PadLeft(int.MaxValue, '*');")]),
        E("M:System.String.PadRight(System.Int32)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.PadRight(1);"),
            T(Aoore, Pre, "_ = \"ab\".PadRight(-1);"),
            TooLarge("_ = \"ab\".PadRight(int.MaxValue);")]),
        E("M:System.String.PadRight(System.Int32,System.Char)", BclModel.StringIntrinsic, throws: [
            T(Nre, Pre, "string s = null!; _ = s.PadRight(1, '*');"),
            T(Aoore, Pre, "_ = \"ab\".PadRight(-1, '*');"),
            TooLarge("_ = \"ab\".PadRight(int.MaxValue, '*');")]),
        // #272: a result past the longest string (0x3FFFFFDF chars) throws OutOfMemoryException,
        // or OverflowException on some OSes (see BclThrow.SizeLimit).
        E("M:System.String.Concat(System.String,System.String)", BclModel.StringIntrinsic, throws: [
            TooLarge("var s = \"a\".PadRight(0x20000000); _ = string.Concat(s, s);", LongString)]),
        E("M:System.String.Concat(System.String,System.String,System.String)", BclModel.StringIntrinsic, throws: [
            TooLarge("var s = \"a\".PadRight(0x15555555); _ = string.Concat(s, s, s);", LongString)]),
        E("M:System.String.Concat(System.String,System.String,System.String,System.String)", BclModel.StringIntrinsic, throws: [
            TooLarge("var s = \"a\".PadRight(0x10000000); _ = string.Concat(s, s, s, s);", LongString)]),
        E("M:System.String.Concat(System.String[])", BclModel.StringIntrinsic, gate: BclTrust.WrittenOutGate, throws: [
            T(Ane, Gated, "string[] v = null!; _ = string.Concat(v);"),
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Concat(new[] { s, s, s, s, s, s, s, s });", LongString)]),
        E("M:System.String.Concat(System.ReadOnlySpan{System.String})", BclModel.StringIntrinsic, gate: BclTrust.WrittenOutGate, throws: [
            TooLarge("var s = \"a\".PadRight(0x8000000); _ = string.Concat((ReadOnlySpan<string>)new[] { s, s, s, s, s, s, s, s });", LongString)]),
        E("M:System.String.ToUpperInvariant", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.ToUpperInvariant();")]),
        E("M:System.String.ToLowerInvariant", BclModel.StringIntrinsic, throws: [T(Nre, Pre, "string s = null!; _ = s.ToLowerInvariant();")]),
    ]);

    // Characters: ASCII classification, IsBetween, invariant casing (#201)
    private static BclEntry[] AreaChars() => Area("Characters",
    [
        E("M:System.Char.IsAscii(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiDigit(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiHexDigit(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiHexDigitLower(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiHexDigitUpper(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiLetter(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiLetterLower(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiLetterOrDigit(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsAsciiLetterUpper(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsBetween(System.Char,System.Char,System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsDigit(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsLetter(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.IsWhiteSpace(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.ToLowerInvariant(System.Char)", BclModel.CharIntrinsic),
        E("M:System.Char.ToUpperInvariant(System.Char)", BclModel.CharIntrinsic),
    ]);

    // Invariant parsing: total TryParse with the invariant culture and an out local (#201)
    private static BclEntry[] AreaParsing() => Area("Invariant parsing",
    [
        E("M:System.Boolean.TryParse(System.String,System.Boolean@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.OutLocalGate),
        E("M:System.Byte.TryParse(System.String,System.IFormatProvider,System.Byte@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Byte.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Byte@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Int16.TryParse(System.String,System.IFormatProvider,System.Int16@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Int16.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int16@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Int32.TryParse(System.String,System.IFormatProvider,System.Int32@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Int32.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int32@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Int64.TryParse(System.String,System.IFormatProvider,System.Int64@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Int64.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Int64@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.SByte.TryParse(System.String,System.IFormatProvider,System.SByte@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.SByte.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.SByte@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.UInt16.TryParse(System.String,System.IFormatProvider,System.UInt16@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.UInt16.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt16@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.UInt32.TryParse(System.String,System.IFormatProvider,System.UInt32@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.UInt32.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt32@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.UInt64.TryParse(System.String,System.IFormatProvider,System.UInt64@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.UInt64.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.UInt64@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Decimal.TryParse(System.String,System.IFormatProvider,System.Decimal@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Decimal.TryParse(System.String,System.Globalization.NumberStyles,System.IFormatProvider,System.Decimal@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.DateOnly.TryParse(System.String,System.IFormatProvider,System.DateOnly@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.DateOnly.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateOnly@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.DateOnly.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateOnly@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantTryParseExactGate),
        E("M:System.TimeOnly.TryParse(System.String,System.IFormatProvider,System.TimeOnly@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.TimeOnly.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.TimeOnly@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.TimeOnly.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.TimeOnly@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantTryParseExactGate),
        E("M:System.DateTime.TryParse(System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTime@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantUniversalDateTimeParseGate),
        E("M:System.DateTime.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTime@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantTryParseExactGate),
        E("M:System.DateTimeOffset.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.DateTimeStyles,System.DateTimeOffset@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantTryParseExactGate),
        E("M:System.TimeSpan.TryParse(System.String,System.IFormatProvider,System.TimeSpan@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.TimeSpan.TryParseExact(System.String,System.String,System.IFormatProvider,System.TimeSpan@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantTryParseExactGate),
        E("M:System.TimeSpan.TryParseExact(System.String,System.String,System.IFormatProvider,System.Globalization.TimeSpanStyles,System.TimeSpan@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantTryParseExactGate),
        E("M:System.Guid.TryParse(System.String,System.Guid@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.OutLocalGate),
        E("M:System.Guid.TryParse(System.String,System.IFormatProvider,System.Guid@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.InvariantParseGate),
        E("M:System.Guid.TryParseExact(System.String,System.String,System.Guid@)", BclModel.InvariantParse, BclUse.Code, gate: BclTrust.GuidExactGate),
    ]);

    // Invariant formatting: culture-invariant ToString (#227)
    private static BclEntry[] AreaFormatting() => Area("Invariant formatting",
    [
        E("M:System.Boolean.ToString", BclModel.InvariantFormat, BclUse.Both),
        E("M:System.Boolean.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.Byte.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.SByte.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.Int16.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.UInt16.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.Int32.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.UInt32.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.Int64.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.UInt64.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.IntPtr.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.UIntPtr.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.Int128.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.UInt128.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Both, gate: BclTrust.InvariantFormatGate),
        E("M:System.Decimal.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.Decimal.ToString(System.String,System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.DateOnly.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.DateOnly.ToString(System.String,System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.TimeOnly.ToString(System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.TimeOnly.ToString(System.String,System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.DateTime.ToString(System.String,System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.DateTimeOffset.ToString(System.String,System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.TimeSpan.ToString", BclModel.InvariantFormat, BclUse.Code),
        E("M:System.TimeSpan.ToString(System.String,System.IFormatProvider)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.InvariantFormatGate),
        E("M:System.Guid.ToString", BclModel.InvariantFormat, BclUse.Code),
        E("M:System.Guid.ToString(System.String)", BclModel.InvariantFormat, BclUse.Code, gate: BclTrust.ConstantFormatGate),
    ]);
}
