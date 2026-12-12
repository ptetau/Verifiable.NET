using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #272: the CLR throws OutOfMemoryException (or OverflowException, by OS and size) when a string would be longer than 0x3FFFFFDF chars or an array would hold more
/// than Array.MaxLength (0x7FFFFFC7) items. Every modelled producer of a longer string or a larger ImmutableArray must prove the
/// result fits. "Proved" cases must verify with no error. "Refuted" cases must get a VER102 naming the limit. "Rejected" cases
/// must get an error naming the limit: a VER102, or a VER103 when the solver cannot build a string that long.
/// </summary>
public class SizeLimitTests
{
    private const string StringLimit = "the longest .NET string";
    private const string ArrayLimit = "the most items a .NET array holds";

    private static string Wrap(string body, string types) => $$"""
        using System;
        using System.Collections.Immutable;
        using System.Linq;
        using Verifiable.Contracts;

        namespace Sample;

        {{types}}

        [Verifiable]
        public static class T
        {
        {{body}}
        }
        """;

    private static async Task<Diagnostic[]> Analyze(string body, string types = "") =>
        (await AnalyzerTestHarness.AnalyzeAsync(Wrap(body, types), new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false)).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join('\n', diags.Select(d => d.Id + ": " + d.GetMessage(CultureInfo.InvariantCulture)));

    private static async Task Proved(string body, string types = "")
    {
        var diags = await Analyze(body, types).ConfigureAwait(false);
        Assert.False(diags.Any(d => d.Id is "AD0001" or "VER104" or "VER106" || d.Severity == DiagnosticSeverity.Error), Show(diags));
    }

    private static async Task Refuted(string body, string limit)
    {
        var diags = await Analyze(body).ConfigureAwait(false);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104" or "VER101" or "VER006");
        Assert.True(diags.Any(d => string.Equals(d.Id, "VER102", StringComparison.Ordinal) && d.GetMessage(CultureInfo.InvariantCulture).Contains(limit, StringComparison.Ordinal)), Show(diags));
    }

    private static async Task Rejected(string body, string limit, string types = "")
    {
        var diags = await Analyze(body, types).ConfigureAwait(false);
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104" or "VER101" or "VER006");
        Assert.True(
            diags.Any(d => d.Id is "VER102" or "VER103" && d.Severity == DiagnosticSeverity.Error && d.GetMessage(CultureInfo.InvariantCulture).Contains(limit, StringComparison.Ordinal)),
            Show(diags));
    }

    // ---- the issue's repro: a pad wider than the longest string ----

    [Fact]
    public Task PadRight_PastTheLimit_IsRefuted() => Refuted("""
        public static int M(int i)
        {
            Spec.Requires(i > 1073741791, "wide");
            _ = "ab".PadRight(i);
            return 1;
        }
        """, StringLimit);

    [Theory]
    [InlineData("s.PadLeft(i)")]
    [InlineData("s.PadRight(i, '.')")]
    public Task Pad_ToAnUnboundedWidth_IsRefuted(string pad) => Refuted($$"""
        public static string M(string s, int i)
        {
            Spec.Requires(s != null && i >= 0, "in");
            return {{pad}};
        }
        """, StringLimit);

    [Theory]
    [InlineData("s.PadLeft(i)")]
    [InlineData("s.PadRight(i, '.')")]
    public Task Pad_ToABoundedWidth_IsProved(string pad) => Proved($$"""
        public static string M(string s, int i)
        {
            Spec.Requires(s != null && i >= 0 && i <= 1000, "in");
            Spec.Ensures<string>(r => r.Length == (i > s.Length ? i : s.Length), "width");
            return {{pad}};
        }
        """);

    [Fact]
    public Task Pad_OfTheLongestString_IsProved() => Proved("""
        public static string M(string s)
        {
            Spec.Requires(s != null, "in");
            return s.PadRight(1073741791);
        }
        """);

    // ---- concatenation ----

    // The issue's `s + s` with s.Length == 1e9 is rejected too, but a program that pins a string that long makes Z3 build a
    // model of 10^9 chars (about 2 GB) to show its premises can hold, so the tests use unbounded strings instead.
    [Fact]
    public Task Concat_OfAStringWithItself_IsRejected() => Rejected("""
        public static string M(string s)
        {
            Spec.Requires(s != null, "in");
            return s + s;
        }
        """, StringLimit);

    [Theory]
    [InlineData("a + b")]
    [InlineData("string.Concat(a, b)")]
    [InlineData("string.Concat(a, \"-\", b)")]
    [InlineData("string.Join(\",\", a, b)")]
    public Task Concat_OfUnboundedStrings_IsRejected(string expr) => Rejected($$"""
        public static string M(string a, string b)
        {
            Spec.Requires(a != null && b != null, "in");
            return {{expr}};
        }
        """, StringLimit);

    // ---- nested concatenations: an inner + is left to the outer one only when the outer one's check covers it ----

    private const string FormattedBox = """
        [Verifiable]
        public sealed record Box(string S)
        {
            public override string ToString() => S;
        }

        [Verifiable]
        public sealed record R(int V)
        {
            public static string operator +(string a, R r) => "x";
        }
        """;

    // A concatenation with a formatted operand has a length only where it fits, so an enclosing check could not see past the
    // limit: the inner + is checked itself (review of #281, F1). Box.ToString returns S, so s + b is 2 GB for a 1 GB s.
    [Theory]
    [InlineData("return s + b + \"\";")]
    [InlineData("return s + 'x' + \"\";")]
    [InlineData("var t = s + b + \"\"; return \"ok\";")]
    public Task Concat_InsideAConcat_WithAFormattedOperand_IsRejected(string statements) => Rejected($$"""
        public static string M(string s, Box b)
        {
            Spec.Requires(s != null && b != null, "in");
            Spec.Ensures<string>(r => r != null, "a string");
            {{statements}}
        }
        """, StringLimit, FormattedBox);

    // A user operator + checks nothing of its string argument, so the s + s inside it is checked itself (review of #281, F2).
    [Theory]
    [InlineData("return (s + s) + r;")]
    [InlineData("Spec.Ensures<string>(x => x == \"x\", \"u\"); return (s + s) + r;")]
    public Task Concat_InsideAUserOperator_IsRejected(string statements) => Rejected($$"""
        public static string M(string s, R r)
        {
            Spec.Requires(s != null && r != null, "in");
            {{statements}}
        }
        """, StringLimit, FormattedBox);

    [Theory]
    [InlineData("return (s + s) + r;")]
    [InlineData("return s + 'x' + \"\";")]
    [InlineData("return s + s + s + s;")]
    public Task Concat_InsideAConcat_OfBoundedStrings_IsProved(string statements) => Proved($$"""
        public static string M(string s, R r)
        {
            Spec.Requires(s != null && r != null && s.Length <= 1000, "in");
            {{statements}}
        }
        """, FormattedBox);

    // An inner s + s that can pass the limit keeps its check, whatever encloses it: an arm of a ?: under a concatenation, the
    // right side of +=, a concatenation with a char, and the right operand of a concatenation (review of #272/#281).
    [Theory]
    [InlineData("return (c ? s + s : \"\") + \"\";")]
    [InlineData("var t = b; t += s + s; return t;")]
    [InlineData("return (s + s) + 'x';")]
    [InlineData("return b + (s + s);")]
    public Task Concat_InsideAnExpression_ThatCanPassTheLimit_IsRejected(string statements) => Rejected($$"""
        public static string M(string s, string b, bool c)
        {
            Spec.Requires(s != null && b != null, "in");
            {{statements}}
        }
        """, StringLimit);

    [Theory]
    [InlineData("return (c ? s + s : \"\") + \"\";", "(c ? s.Length * 2 : 0)")]
    [InlineData("var t = b; t += s + s; return t;", "b.Length + s.Length * 2")]
    [InlineData("return (s + s) + 'x';", "s.Length * 2 + 1", "<=")]
    [InlineData("return b + (s + s);", "b.Length + s.Length * 2")]
    public Task Concat_InsideAnExpression_OfBoundedStrings_IsProved(string statements, string length, string relation = "==") => Proved($$"""
        public static string M(string s, string b, bool c)
        {
            Spec.Requires(s != null && b != null && s.Length <= 1000 && b.Length <= 1000, "in");
            Spec.Ensures<string>(r => r.Length {{relation}} {{length}}, "length");
            {{statements}}
        }
        """);

    // ---- strings read from fields and carried round loops are real strings, so they fit ----

    [Theory]
    [InlineData("b.S + \"\"")]
    [InlineData("b.S.Substring(0, b.S.Length / 2) + b.S.Substring(b.S.Length / 2)")]
    public Task Concat_OfAFieldThatCannotGrow_IsProved(string expr) => Proved($$"""
        public static string M(Box b)
        {
            Spec.Requires(b != null && b.S != null, "in");
            return {{expr}};
        }
        """, FormattedBox);

    [Fact]
    public Task Concat_OfAStringCarriedRoundALoop_IsProved() => Proved("""
        public static string M(string s, int n)
        {
            Spec.Requires(s != null && n >= 0 && n < 100, "in");
            var t = s;
            var i = 0;
            while (i < n)
            {
                Spec.LoopInvariant(i >= 0 && i <= n && t != null, "t is a string");
                Spec.Decreases(n - i, "n - i shrinks");
                t = t.Trim();
                i++;
            }

            return t + "";
        }
        """);

    [Theory]
    [InlineData("a + b", "a.Length + b.Length")]
    [InlineData("a + b + a", "a.Length * 2 + b.Length")]
    [InlineData("string.Concat(a, b)", "a.Length + b.Length")]
    [InlineData("string.Concat(a, \"-\", b)", "a.Length + b.Length + 1")]
    [InlineData("string.Join(\",\", a, b)", "a.Length + b.Length + 1")]
    [InlineData("a + 'x'", "a.Length + 1", "<=")]
    [InlineData("a + true", "a.Length + 5", "<=")]
    public Task Concat_OfBoundedStrings_IsProved(string expr, string length, string relation = "==") => Proved($$"""
        public static string M(string a, string b)
        {
            Spec.Requires(a != null && b != null && a.Length <= 1000 && b.Length <= 1000, "in");
            Spec.Ensures<string>(r => r.Length {{relation}} {{length}}, "length");
            return {{expr}};
        }
        """);

    [Fact]
    public Task CompoundConcat_OfBoundedStrings_IsProved() => Proved("""
        public static string M(string a, string b)
        {
            Spec.Requires(a != null && b != null && a.Length <= 1000 && b.Length <= 1000, "in");
            Spec.Ensures<string>(r => r.Length == a.Length + b.Length, "length");
            var s = a;
            s += b;
            return s;
        }
        """);

    [Fact]
    public Task Replace_ThatGrowsAnUnboundedString_IsRejected() => Rejected("""
        public static string M(string s)
        {
            Spec.Requires(s != null, "in");
            return s.Replace("a", "bb");
        }
        """, StringLimit);

    [Theory]
    [InlineData("s.Replace(\"ab\", \"a\")", "true")]
    [InlineData("s.Replace(\"a\", \"bb\")", "s.Length <= 1000")]
    public Task Replace_ThatFits_IsProved(string expr, string pre) => Proved($$"""
        public static string M(string s)
        {
            Spec.Requires(s != null && {{pre}}, "in");
            return {{expr}};
        }
        """);

    // The length facts of a replacement must hold whether it grows, shrinks or keeps the text: a wrong one makes the premises
    // contradict, and every claim is then "proved" (found by the text translation validation).
    [Theory]
    [InlineData("s.Replace(s, \"\") == \"\"")]
    [InlineData("s.Replace(\"ab\", \"x\") == \"x\"")]
    [InlineData("s.Replace(\"a\", \"a\") == \"ab\"")]
    [InlineData("s.Replace(\"a\", \"bb\") == \"bbb\"")]
    [InlineData("s.Replace(s, s.Replace(\"ab\", s)) == \"ab\"")]
    [InlineData("s.Trim('a') + s == \"bab\"")]
    public async Task LengthFacts_OnPinnedText_KeepTheResultExact(string fact)
    {
        var body = $$"""
            public static bool M(string s)
            {
                Spec.Requires(s == "ab", "pinned");
                Spec.Ensures<bool>(r => r, "fact");
                return {{fact}};
            }
            """;
        await Proved(body);
        var diags = await Analyze(body.Replace("Spec.Ensures<bool>(r => r,", "Spec.Ensures<bool>(r => !r,", StringComparison.Ordinal));
        Assert.True(diags.Any(d => string.Equals(d.Id, "VER102", StringComparison.Ordinal)), "The wrong claim must be refuted, not proved from contradicting premises:\n" + Show(diags));
    }

    // ---- ImmutableArray: backed by a T[], so at most Array.MaxLength items ----

    [Theory]
    [InlineData("xs.Add(1)")]
    [InlineData("xs.Insert(0, 1)")]
    [InlineData("xs.AddRange(xs)")]
    public Task ImmutableArray_GrowingAnUnboundedArray_IsRefuted(string expr) => Refuted($$"""
        public static ImmutableArray<int> M(ImmutableArray<int> xs)
        {
            Spec.Requires(!xs.IsDefault, "set");
            return {{expr}};
        }
        """, ArrayLimit);

    [Theory]
    [InlineData("xs.Add(1)", "xs.Length + 1")]
    [InlineData("xs.Insert(0, 1)", "xs.Length + 1")]
    [InlineData("xs.AddRange(xs)", "xs.Length * 2")]
    public Task ImmutableArray_GrowingABoundedArray_IsProved(string expr, string length) => Proved($$"""
        public static ImmutableArray<int> M(ImmutableArray<int> xs)
        {
            Spec.Requires(!xs.IsDefault && xs.Length <= 1000, "set");
            Spec.Ensures<ImmutableArray<int>>(r => r.Length == {{length}}, "length");
            return {{expr}};
        }
        """);

    [Fact]
    public Task ImmutableArray_FromAnUnboundedList_IsRefuted() => Refuted("""
        public static ImmutableArray<int> M(ImmutableList<int> xs) => xs.ToImmutableArray();
        """, ArrayLimit);

    [Fact]
    public Task ImmutableArray_FromABoundedList_IsProved() => Proved("""
        public static ImmutableArray<int> M(ImmutableList<int> xs)
        {
            Spec.Requires(xs.Count <= 1000, "small");
            Spec.Ensures<ImmutableArray<int>>(r => r.Length == xs.Count, "same");
            return xs.ToImmutableArray();
        }
        """);

    [Fact]
    public Task ImmutableArray_FromAnArray_IsProved() => Proved("""
        public static ImmutableArray<int> M(ImmutableArray<int> xs)
        {
            Spec.Requires(!xs.IsDefault, "set");
            return xs.Where(x => x > 0).ToImmutableArray();
        }
        """);
}
