using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The char, ordinal string and invariant TryParse models of #201. Each case is a method body: "proved" ones must verify with no
/// error, "refuted" ones must get a VER102 (an obligation the solver refutes), "refused" ones a VER006 or VER101.
/// </summary>
public class TextModelTests
{
    private static string Wrap(string body) => $$"""
        using System;
        using System.Globalization;
        using Verifiable.Contracts;

        namespace Sample;

        [Verifiable]
        public static class T
        {
        {{body}}
        }
        """;

    private static async Task<Diagnostic[]> Analyze(string body) =>
        (await AnalyzerTestHarness.AnalyzeAsync(Wrap(body), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();

    private static async Task Proved(string body)
    {
        var diags = await Analyze(body);
        var errors = diags.Where(d => d.Id == "AD0001" || d.Id == "VER104" || d.Severity == DiagnosticSeverity.Error || d.Id == "VER106").ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => d.Id + ": " + d.GetMessage())));
    }

    private static async Task Refuted(string body, string? messagePart = null)
    {
        var diags = await Analyze(body);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104" or "VER101" or "VER006" or "VER103");
        Assert.True(diags.Any(d => d.Id == "VER102" && (messagePart is null || d.GetMessage().Contains(messagePart, System.StringComparison.Ordinal))),
            string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
    }

    private static async Task Refused(string body)
    {
        var diags = await Analyze(body);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        Assert.True(diags.Any(d => d.Id is "VER006" or "VER101"), string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage())));
    }

    // ---- char ----

    [Theory]
    [InlineData("char.IsAsciiDigit(c) == (c >= '0' && c <= '9')")]
    [InlineData("char.IsAsciiLetter(c) == ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))")]
    [InlineData("char.IsAsciiLetterLower(c) == (c >= 'a' && c <= 'z')")]
    [InlineData("char.IsAsciiLetterUpper(c) == (c >= 'A' && c <= 'Z')")]
    [InlineData("char.IsAsciiLetterOrDigit(c) == (char.IsAsciiLetter(c) || char.IsAsciiDigit(c))")]
    [InlineData("char.IsAsciiHexDigit(c) == (char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))")]
    [InlineData("char.IsAsciiHexDigitLower(c) == (char.IsAsciiDigit(c) || (c >= 'a' && c <= 'f'))")]
    [InlineData("char.IsAsciiHexDigitUpper(c) == (char.IsAsciiDigit(c) || (c >= 'A' && c <= 'F'))")]
    [InlineData("char.IsAscii(c) == (c < 128)")]
    [InlineData("char.IsBetween(c, 'a', 'z') == (c >= 'a' && c <= 'z')")]
    [InlineData("char.IsBetween(c, 'z', 'a') == (c >= 'z' || c <= 'a')")]
    [InlineData("c >= 128 || char.IsDigit(c) == char.IsAsciiDigit(c)")]
    [InlineData("c >= 128 || char.IsLetter(c) == char.IsAsciiLetter(c)")]
    [InlineData("char.IsWhiteSpace(c) == (c == ' ' || (c >= 9 && c <= 13) || c == 0x85 || c == 0xA0 || c == 0x1680 || (c >= 0x2000 && c <= 0x200A) || c == 0x2028 || c == 0x2029 || c == 0x202F || c == 0x205F || c == 0x3000)")]
    [InlineData("!char.IsAsciiLetterLower(c) || char.ToUpperInvariant(c) == (char)(c - 32)")]
    [InlineData("c >= 128 || char.IsAsciiLetterUpper(c) || char.ToLowerInvariant(c) == c")]
    [InlineData("char.ToUpperInvariant('q') == 'Q' && char.ToLowerInvariant('Q') == 'q' && char.ToUpperInvariant('1') == '1'")]
    [InlineData("char.ToUpperInvariant(c) <= '\\uffff'")]
    public Task CharFacts_AreProved(string fact) => Proved($$"""
        public static bool M(char c)
        {
            Spec.Ensures<bool>(r => r, "fact");
            return {{fact}};
        }
        """);

    [Theory]
    [InlineData("!char.IsDigit(c) || char.IsAsciiDigit(c)")]
    [InlineData("!char.IsLetter(c) || char.IsAsciiLetter(c)")]
    [InlineData("c < 128 || char.ToUpperInvariant(c) >= 128")]
    [InlineData("c < 128 || char.ToLowerInvariant(c) >= 128")]
    [InlineData("!char.IsWhiteSpace(c) || c < 128")]
    [InlineData("char.IsBetween(c, 'z', 'a') == false")]
    public Task WrongCharFacts_AreRefuted(string fact) => Refuted($$"""
        public static bool M(char c)
        {
            Spec.Ensures<bool>(r => r, "fact");
            return {{fact}};
        }
        """);

    [Fact]
    public Task LineBreakCharsInAContract_Compile() => Proved("""
        public static bool M(string s)
        {
            Spec.Requires(s == "a\u0085" || s == "\u2028" || s == "\u0001\u2029", "pinned");
            Spec.Ensures<bool>(r => r == (s != "a\u0085") && char.IsWhiteSpace('\u0085'), "white");
            return char.IsWhiteSpace(s[s.Length - 1]) && s[0] != 'a';
        }
        """);

    [Fact]
    public Task CharClassification_IsUsableInSpecifications() => Proved("""
        public static char Up(char c)
        {
            Spec.Requires(char.IsAsciiLetterLower(c), "a lower ASCII letter");
            Spec.Ensures<char>(r => char.IsAsciiLetterUpper(r) && r == char.ToUpperInvariant(c), "its capital");
            return (char)(c - 32);
        }
        """);

    // ---- string ----

    [Theory]
    [InlineData("string.Empty == \"\" && string.Empty.Length == 0")]
    [InlineData("\"abc\"[1] == 'b'")]
    [InlineData("\"abcdef\".Substring(2) == \"cdef\" && \"abcdef\".Substring(1, 3) == \"bcd\" && \"ab\".Substring(2) == \"\"")]
    [InlineData("\"abcabc\".IndexOf('c') == 2 && \"abcabc\".IndexOf('c', 3) == 5 && \"abcabc\".IndexOf('c', 3, 2) == -1 && \"abc\".IndexOf('z') == -1")]
    [InlineData("\"abcabc\".IndexOf(\"bc\", StringComparison.Ordinal) == 1 && \"abcabc\".IndexOf(\"bc\", 2, StringComparison.Ordinal) == 4 && \"abc\".IndexOf(\"\", 3, StringComparison.Ordinal) == 3")]
    [InlineData("\"abcabc\".IndexOf(\"bc\", 2, 3, StringComparison.Ordinal) == -1 && \"abcabc\".IndexOf(\"bc\", 2, 4, StringComparison.Ordinal) == 4")]
    [InlineData("\"abcabc\".LastIndexOf('b') == 4 && \"abc\".LastIndexOf('z') == -1 && \"aaa\".LastIndexOf(\"aa\", StringComparison.Ordinal) == 1 && \"abc\".LastIndexOf(\"\", StringComparison.Ordinal) == 3")]
    [InlineData("\"a\".Equals(\"a\", StringComparison.Ordinal) && !\"a\".Equals(null, StringComparison.Ordinal) && string.Equals(null, null) && !string.Equals(\"a\", \"A\", StringComparison.Ordinal)")]
    [InlineData("string.CompareOrdinal(\"a\", \"B\") > 0 && string.CompareOrdinal(\"abc\", \"abd\") < 0 && string.CompareOrdinal(null, \"\") < 0 && string.Compare(\"x\", \"x\", StringComparison.Ordinal) == 0")]
    [InlineData("\"aaa\".Replace(\"aa\", \"b\") == \"ba\" && \"abc\".Replace(\"b\", null) == \"ac\" && \"aXa\".Replace('a', 'z') == \"zXz\" && \"ab\".Replace(\"b\", \"c\", StringComparison.Ordinal) == \"ac\"")]
    [InlineData("\"xxaxx\".Trim('x') == \"a\" && \"  a \".TrimStart() == \"a \" && \"  a \".TrimEnd() == \"  a\" && \"xx\".Trim('x') == \"\" && \"xxa\".TrimStart('x') == \"a\" && \"axx\".TrimEnd('x') == \"a\"")]
    [InlineData("\"ab\".PadLeft(4) == \"  ab\" && \"ab\".PadRight(4, '*') == \"ab**\" && \"abc\".PadLeft(2) == \"abc\"")]
    [InlineData("string.Concat(\"a\", null) == \"a\" && string.Concat(\"a\", \"b\", \"c\") == \"abc\" && string.Concat(null, null, null, null) == \"\"")]
    [InlineData("\"aB1-z\".ToUpperInvariant() == \"AB1-Z\" && \"aB1-Z\".ToLowerInvariant() == \"ab1-z\"")]
    public Task StringFacts_OnConstants_AreProved(string fact) => Proved($$"""
        public static bool M()
        {
            Spec.Ensures<bool>(r => r, "fact");
            return {{fact}};
        }
        """);

    [Theory]
    [InlineData("s.Substring(i).Length == s.Length - i", "i >= 0 && i <= s.Length")]
    [InlineData("s.Substring(0, i) + s.Substring(i) == s", "i >= 0 && i <= s.Length")]
    [InlineData("s.IndexOf('x') < s.Length && s.IndexOf('x') >= -1", "true")]
    [InlineData("s.IndexOf('x') == -1 || s[s.IndexOf('x')] == 'x'", "true")]
    [InlineData("s.LastIndexOf('x') == -1 || s[s.LastIndexOf('x')] == 'x'", "true")]
    [InlineData("s.IndexOf(\"\", StringComparison.Ordinal) == 0", "true")]
    [InlineData("s.Contains('x') == (s.IndexOf('x') >= 0)", "true")]
    [InlineData("(string.CompareOrdinal(s, s) == 0) && (string.CompareOrdinal(s, \"\") >= 0)", "true")]
    [InlineData("(string.CompareOrdinal(s, \"a\") < 0) == (string.CompareOrdinal(\"a\", s) > 0)", "true")]
    [InlineData("s.Replace('a', 'b').Length == s.Length", "true")]
    [InlineData("s.TrimStart().Length <= s.Length && s.TrimEnd().Length <= s.Length && s.Trim('x').Length <= s.Length", "true")]
    [InlineData("s.PadLeft(i).Length == (i > s.Length ? i : s.Length)", "i >= 0 && i <= 1000")]
    [InlineData("s.PadRight(i, '.').StartsWith(s, StringComparison.Ordinal)", "i >= 0 && i <= 1000")]
    [InlineData("s.ToUpperInvariant().Length == s.Length && s.ToLowerInvariant().Length == s.Length", "true")]
    [InlineData("s[0] != 'a' || s.ToUpperInvariant()[0] == 'A'", "s.Length > 0")]
    [InlineData("string.Concat(s, \"!\").Length == s.Length + 1", "s.Length <= 1000")]
    [InlineData("s.Equals(\"ab\", StringComparison.Ordinal) == (s == \"ab\")", "true")]
    public Task StringFacts_OnParameters_AreProved(string fact, string pre) => Proved($$"""
        public static bool M(string s, int i)
        {
            Spec.Requires(s != null && {{pre}}, "in");
            Spec.Ensures<bool>(r => r, "fact");
            return {{fact}};
        }
        """);

    [Theory]
    [InlineData("s.Substring(i).Length == s.Length - i", "i >= 0")]
    [InlineData("s.Substring(i, 2) == \"\"", "i >= 0")]
    [InlineData("s[i] == s[i]", "i >= 0 && i <= s.Length")]
    [InlineData("s.IndexOf('a', i) >= -1", "i >= 0")]
    [InlineData("s.IndexOf('a', 0, i) >= -1", "i >= 0")]
    [InlineData("s.IndexOf(\"a\", i, StringComparison.Ordinal) >= -1", "i >= -1")]
    [InlineData("s.PadLeft(i).Length >= 0", "true")]
    [InlineData("s.Replace(t, \"x\").Length >= 0", "t != null")]
    [InlineData("s.Replace(t!, \"x\").Length >= 0", "true")]
    [InlineData("s.IndexOf(t!, StringComparison.Ordinal) >= -1", "true")]
    [InlineData("t!.ToUpperInvariant().Length >= 0", "true")]
    [InlineData("t!.Trim('x').Length >= 0", "true")]
    public Task ThrowingCalls_AreRefuted(string fact, string pre) => Refuted($$"""
        public static bool M(string s, string? t, int i)
        {
            Spec.Requires(s != null && {{pre}}, "in");
            return {{fact}};
        }
        """);

    [Theory]
    [InlineData("string.CompareOrdinal(s, \"b\") == -1", "s == \"a\"")]
    [InlineData("string.CompareOrdinal(s, \"a\") == 1", "s == \"b\"")]
    [InlineData("s.ToUpperInvariant() == s", "s.Length == 1 && s[0] > 'z'")]
    [InlineData("s.ToLowerInvariant()[0] >= 128", "s.Length == 1 && s[0] >= 128")]
    [InlineData("s.LastIndexOf(\"\", StringComparison.Ordinal) == s.Length - 1", "true")]
    [InlineData("s.Trim() == s.TrimStart()", "true")]
    public Task WrongStringFacts_AreRefuted(string fact, string pre) => Refuted($$"""
        public static bool M(string s)
        {
            Spec.Requires(s != null && {{pre}}, "in");
            Spec.Ensures<bool>(r => r, "fact");
            return {{fact}};
        }
        """);

    [Theory]
    [InlineData("s.IndexOf(\"a\")")]
    [InlineData("s.IndexOf(\"a\", StringComparison.CurrentCulture)")]
    [InlineData("s.LastIndexOf(\"a\")")]
    [InlineData("string.Compare(s, \"a\")")]
    [InlineData("string.Compare(s, \"a\", StringComparison.OrdinalIgnoreCase)")]
    [InlineData("s.ToUpper().Length")]
    public Task CultureSensitiveOverloads_AreRefused(string call) => Refused($$"""
        public static int M(string s)
        {
            Spec.Requires(s != null, "in");
            return {{call}} is int n ? n : 0;
        }
        """);

    [Fact]
    public async Task IntResults_AreExact_UnderCheckedArithmetic()
    {
        var source = """
            using System;
            using System.Globalization;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            [CheckedArithmetic]
            public static class T
            {
                public static int Find(string s, char c)
                {
                    Spec.Requires(s != null, "in");
                    Spec.Ensures<int>(r => r >= -1 && r < s.Length, "an index");
                    return s.IndexOf(c);
                }

                public static bool Facts()
                {
                    Spec.Ensures<bool>(r => r, "exact");
                    return "abcabc".IndexOf("c", 3, StringComparison.Ordinal) == 5 && "abc".LastIndexOf('a') == 0
                        && string.CompareOrdinal("a", "b") < 0 && int.TryParse("-7", CultureInfo.InvariantCulture, out var v) && v == -7
                        && long.TryParse("9223372036854775807", CultureInfo.InvariantCulture, out var w) && w == long.MaxValue;
                }

                public static int Parse(string? s)
                {
                    Spec.Ensures<int>(r => r >= -1 && r <= 100, "bounded");
                    return int.TryParse(s, CultureInfo.InvariantCulture, out var v) && v >= 0 && v <= 100 ? v : -1;
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var errors = diags.Where(d => d.Id == "AD0001" || d.Severity == DiagnosticSeverity.Error || d.Id == "VER106").ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(d => d.Id + ": " + d.GetMessage())));
    }

    // ---- TryParse ----

    [Theory]
    [InlineData("int", "\" -0042\\0\"", "true", "-42")]
    [InlineData("int", "\"2147483648\"", "false", "0")]
    [InlineData("int", "\"-2147483648\"", "true", "int.MinValue")]
    [InlineData("int", "\"\\u00a012\"", "false", "0")]
    [InlineData("int", "\"12\\0 \"", "false", "0")]
    [InlineData("int", "\"\\t+7 \\r\\n\"", "true", "7")]
    [InlineData("uint", "\"-0\"", "true", "0u")]
    [InlineData("uint", "\"-1\"", "false", "0u")]
    [InlineData("byte", "\"255\"", "true", "(byte)255")]
    [InlineData("byte", "\"256\"", "false", "(byte)0")]
    [InlineData("sbyte", "\"-128\"", "true", "(sbyte)-128")]
    [InlineData("short", "\"0x10\"", "false", "(short)0")]
    [InlineData("ushort", "\"00000000000000000000065535\"", "true", "(ushort)65535")]
    [InlineData("long", "\"-9223372036854775808\"", "true", "long.MinValue")]
    [InlineData("ulong", "\"18446744073709551615\"", "true", "ulong.MaxValue")]
    [InlineData("ulong", "\"18446744073709551616\"", "false", "0ul")]
    public Task TryParse_OnConstants_IsExact(string type, string text, string ok, string value) => Proved($$"""
        public static bool M()
        {
            Spec.Ensures<bool>(r => r, "exact");
            var parsed = {{type}}.TryParse({{text}}, CultureInfo.InvariantCulture, out var v);
            var styled = {{type}}.TryParse({{text}}, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w);
            return parsed == {{ok}} && v == {{value}} && styled == parsed && w == v;
        }
        """);

    [Theory]
    [InlineData("\"true\"", "true", "true")]
    [InlineData("\"\\0 FaLsE\\u3000\"", "true", "false")]
    [InlineData("\"yes\"", "false", "false")]
    [InlineData("\"\\u212Arue\"", "false", "false")]
    [InlineData("\"t rue\"", "false", "false")]
    public Task BoolTryParse_OnConstants_IsExact(string text, string ok, string value) => Proved($$"""
        public static bool M()
        {
            Spec.Ensures<bool>(r => r, "exact");
            var parsed = bool.TryParse({{text}}, out var v);
            return parsed == {{ok}} && v == {{value}};
        }
        """);

    [Fact]
    public Task TryParse_OnAParameter_StatesItsGeneralFacts() => Proved("""
        public static int M(string? s)
        {
            Spec.Ensures<int>(r => r >= -1 && r <= 999, "in range");
            if (int.TryParse(s, CultureInfo.InvariantCulture, out var v) && v >= 0 && v <= 999) return v;
            return -1;
        }

        public static bool N(string? s)
        {
            Spec.Ensures<bool>(r => r, "facts");
            var ok = byte.TryParse(s, CultureInfo.InvariantCulture, out var b);
            return (ok || b == 0) && (!ok || s != null) && (s != null || !ok);
        }

        public static bool P(string? s)
        {
            Spec.Ensures<bool>(r => r, "facts");
            var ok = bool.TryParse(s, out var b);
            return ok || !b;
        }
        """);

    [Fact]
    public Task TryParse_WrongClaim_IsRefuted() => Refuted("""
        public static int M(string s)
        {
            Spec.Requires(s != null, "in");
            Spec.Ensures<int>(r => r >= 0, "claims non-negative");
            return int.TryParse(s, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }
        """);

    [Theory]
    [InlineData("int.TryParse(s, out var v)")]
    [InlineData("int.TryParse(s, CultureInfo.CurrentCulture, out var v)")]
    [InlineData("int.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v)")]
    [InlineData("int.TryParse(s, NumberStyles.Integer, null, out var v)")]
    [InlineData("double.TryParse(s, CultureInfo.InvariantCulture, out var v)")]
    // The invariant decimal and Guid forms are modelled since #227 (BusinessParsingAndFormattingTests); the culture-sensitive ones stay refused.
    [InlineData("decimal.TryParse(s, out var v)")]
    [InlineData("decimal.TryParse(s, CultureInfo.CurrentCulture, out var v)")]
    public Task OtherTryParseOverloads_AreRefused(string call) => Refused($$"""
        public static bool M(string s)
        {
            return {{call}};
        }
        """);

    [Fact]
    public Task InvariantCulture_OutsideTryParse_IsRefused() => Refused("""
        public static bool M()
        {
            var c = CultureInfo.InvariantCulture;
            return c != null;
        }
        """);

    [Fact]
    public Task SearchAndIndexFacts_WithCharParameters_AreProved() => Proved("""
        #nullable enable
        public static string Strip(string s)
        {
            Spec.Requires(s != null, "Text.");
            Spec.Ensures<string>(r => r.Length <= s.Length && "//a/".Trim('/') == "a", "Unchanged.");
            return s.Trim('/');
        }
        public static string Join2(string? a, string? b)
        {
            Spec.Requires((a == null || a.Length <= 1000) && (b == null || b.Length <= 1000), "Short texts.");
            Spec.Ensures<string>(r => r != null && r.Length == (a == null ? 0 : a.Length) + (b == null ? 0 : b.Length) && string.Concat(null, "x", null) == "x", "Nulls as empty.");
            return string.Concat(a, b);
        }
        public static int Last(string s, char c)
        {
            Spec.Requires(s != null, "Text is given.");
            Spec.Ensures<int>(r => (r == -1) == !s.Contains(c) && (r == -1 || s[r] == c), "The last one.");
            return s.LastIndexOf(c);
        }
        public static bool Found(string s, char c)
        {
            Spec.Requires(s != null, "Text is given.");
            Spec.Ensures<bool>(r => r, "found where it says.");
            var k = s.IndexOf(c);
            return k == -1 || s[k] == c;
        }
        public static char At(string s, int i)
        {
            Spec.Requires(s != null && i >= 0 && i < s.Length, "A valid index.");
            Spec.Ensures<char>(r => s.Contains(r) && s.Substring(i, 1) == r.ToString(), "The code unit.");
            return s[i];
        }
        """);
}
