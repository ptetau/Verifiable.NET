using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>ReadOnlySpan&lt;T&gt;</c>, <c>ReadOnlyMemory&lt;T&gt;</c>, <c>System.Index</c> and <c>System.Range</c> (#203): a span is a pure immutable sequence (a
/// span of char is a string that is never null), <c>^k</c> and <c>a..b</c> index a string, an ImmutableArray, an ImmutableList, a span or a memory
/// with the exact bounds the compiler's calls check, and what is not modelled (equality, arrays, enumeration) is refused.
/// </summary>
public class SpanIndexRangeTests
{
    private static async Task<Diagnostic[]> RunAsync(string body, bool gatekeeper = true, string attributes = "")
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Collections.Immutable;
            using System.Text.RegularExpressions;
            using Verifiable.Contracts;

            namespace Sample;

            public sealed record Holder(ReadOnlyMemory<int> Items);

            [Verifiable]
            {{attributes}}
            public static class C
            {
                {{body}}
            }
            """;
        return gatekeeper
            ? (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray()
            : (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableSmtAnalyzer())).ToArray();
    }

    private static string Show(Diagnostic[] d) => string.Join("\n", d.Where(x => x.Severity >= DiagnosticSeverity.Warning).Select(x => x.ToString()));

    private static void AssertProved(Diagnostic[] d) =>
        Assert.False(d.Any(x => x.Severity == DiagnosticSeverity.Error || x.Id is "VER101" or "VER106" or "VER103"), Show(d));

    private static void AssertRejected(Diagnostic[] d, string id) =>
        Assert.True(d.Any(x => x.Id == id && x.Severity >= DiagnosticSeverity.Warning), Show(d));

    // ---- spans

    [Fact]
    public async Task ASpanOfAString_HasTheStringsLengthAndChars()
    {
        AssertProved(await RunAsync("""
            public static int Len(string? s)
            {
                Spec.Ensures<int>(r => r == (s == null ? 0 : s.Length), "A null string has an empty span.");
                return s.AsSpan().Length;
            }

            public static char At(string? s, int i)
            {
                Spec.Requires(s != null && i >= 0 && i < s.Length, "In range.");
                Spec.Ensures<char>(r => r == s[i], "The span has the string's chars.");
                return s.AsSpan()[i];
            }

            public static int Window(string? s, int k, int n)
            {
                Spec.Requires(s != null && k >= 0 && n >= 0 && k <= s.Length - n, "A window.");
                Spec.Ensures<int>(r => r == n, "Its length.");
                return s.AsSpan(k, n).Length;
            }
            """));
    }

    [Fact]
    public async Task AReadOnlySpanOfCharParameter_IsAStringThatIsNeverNull()
    {
        // It was a sort mismatch (VER103) before: a span parameter had a sort of its own, and Regex.IsMatch read it as a string.
        AssertProved(await RunAsync("""
            public static bool IsAs(ReadOnlySpan<char> s) => Regex.IsMatch(s, "^a+$");

            public static bool Same(string? t)
            {
                Spec.Requires(t != null, "A string.");
                Spec.Ensures<bool>(r => r == Regex.IsMatch(t, "^a+$"), "The span overload agrees with the string's.");
                return IsAs(t);
            }

            public static int Size(ReadOnlySpan<char> s)
            {
                Spec.Ensures(Spec.Result<int>() == s.Length, "Its length.");
                return s.Length;
            }

            public static int Empty()
            {
                Spec.Ensures<int>(r => r == 0, "default is the empty span.");
                ReadOnlySpan<char> s = default;
                return s.Length;
            }
            """));
    }

    [Fact]
    public async Task ASpanOfInt_IsASequence()
    {
        AssertProved(await RunAsync("""
            public static int Second(ReadOnlySpan<int> s)
            {
                Spec.Requires(s.Length >= 2, "Two items.");
                Spec.Ensures(Spec.Result<int>() == s[1], "The second.");
                return s[1];
            }

            public static int Literal()
            {
                Spec.Ensures<int>(r => r == 30, "The last of three.");
                ReadOnlySpan<int> s = [10, 20, 30];
                return s[^1];
            }

            public static int Skip(ReadOnlySpan<int> s)
            {
                Spec.Requires(s.Length >= 1, "An item to skip.");
                Spec.Ensures(Spec.Result<int>() == s.Length - 1, "One fewer.");
                return s[1..].Length;
            }
            """));
    }

    [Fact]
    public async Task ADefaultImmutableArray_HasAnEmptySpan_ButNoLength()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableArray<int> a)
            {
                Spec.Requires(a.IsDefault, "Default.");
                Spec.Ensures<int>(r => r == 0, "Its span is empty.");
                return a.AsSpan().Length;
            }
            """));
        AssertRejected(await RunAsync("""
            public static int G(ImmutableArray<int> a)
            {
                Spec.Ensures<int>(r => r >= 0, "A length.");
                return a[..].Length;
            }
            """), "VER102");
    }

    [Fact]
    public async Task ASpanOfAnImmutableArray_ReadsTheItemsItWasMadeFrom()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableArray<int> a, int i)
            {
                Spec.Requires(!a.IsDefault && i >= 0 && i < a.Length, "In range.");
                Spec.Ensures<int>(r => r == a[i], "The same item.");
                return a.AsSpan()[i];
            }

            public static int G(ImmutableArray<int> a)
            {
                Spec.Requires(!a.IsDefault && a.Length >= 3, "Three items.");
                Spec.Ensures<int>(r => r == a[2], "Slice(1, 2)[1] is item 2.");
                return a.AsMemory().Slice(1, 2).Span[1];
            }
            """));
    }

    [Theory]
    [InlineData("public static int F(ImmutableArray<int> a, int i) { Spec.Requires(!a.IsDefault && i <= a.Length, \"x\"); return a.AsSpan()[i]; }")]
    [InlineData("public static int F(ImmutableArray<int> a, int i) { Spec.Requires(!a.IsDefault && i >= 0, \"x\"); return a.AsSpan().Slice(i).Length; }")]
    [InlineData("public static int F(ImmutableArray<int> a, int i, int n) { Spec.Requires(!a.IsDefault && i >= 0 && n >= 0 && i <= a.Length, \"x\"); return a.AsSpan().Slice(i, n).Length; }")]
    [InlineData("public static int F(string? s, int i) { Spec.Requires(s != null, \"x\"); return s.AsSpan(i).Length; }")]
    [InlineData("public static int F(string? s, int i) { Spec.Requires(i >= 0, \"x\"); return s.AsSpan(i).Length; }")]
    [InlineData("public static int F(string? s, int i, int n) { Spec.Requires(s != null && i >= 0 && i <= s.Length, \"x\"); return s.AsMemory(i, n).Length; }")]
    public async Task AnOutOfRangeSpanAccess_IsRefuted(string member)
    {
        AssertRejected(await RunAsync(member), "VER102");
    }

    // ---- ^k and a..b

    [Fact]
    public async Task IndexFromTheEndAndRanges_OnAStringAndAnImmutableArray_ProveTheirMeaning()
    {
        AssertProved(await RunAsync("""
            public static char Last(string? s)
            {
                Spec.Requires(s != null && s.Length > 0, "A char.");
                Spec.Ensures<char>(r => r == s[s.Length - 1], "^1.");
                return s[^1];
            }

            public static string Inner(string? s)
            {
                Spec.Requires(s != null && s.Length >= 2, "Two chars.");
                Spec.Ensures<string>(r => r == s.Substring(1, s.Length - 2), "1..^1.");
                return s[1..^1];
            }

            public static int Fixed(ImmutableArray<int> a)
            {
                Spec.Requires(!a.IsDefault && a.Length >= 2, "Two items.");
                Spec.Ensures<int>(r => r == a[a.Length - 2], "^2.");
                return a[^2];
            }

            public static int Cut(ImmutableArray<int> a, int k)
            {
                Spec.Requires(!a.IsDefault && k >= 0 && k <= a.Length, "A start.");
                Spec.Ensures<int>(r => r == k, "..k has k items.");
                return a[..k].Length;
            }

            public static int ListEnd(ImmutableList<int> l)
            {
                Spec.Requires(l is not null && l.Count > 0, "An item.");
                Spec.Ensures<int>(r => r == l[l.Count - 1], "^1.");
                return l[^1];
            }
            """));
    }

    [Theory]
    [InlineData("public static char F(string s, int k) { Spec.Requires(s != null && k >= 0, \"x\"); return s[^k]; }")]
    [InlineData("public static char F(string s) { Spec.Requires(s != null, \"x\"); return s[^0]; }")]
    [InlineData("public static char F(string s) { Spec.Requires(s != null, \"x\"); return s[^1]; }")]
    [InlineData("public static string F(string s, int a, int b) { Spec.Requires(s != null && a >= 0 && b >= 0, \"x\"); return s[a..b]; }")]
    [InlineData("public static string F(string s, int k) { Spec.Requires(s != null && k >= 0 && k <= 9, \"x\"); return s[^k..]; }")]
    [InlineData("public static string F(string? s) { return s![1..]; }")]
    [InlineData("public static int F(ImmutableArray<int> a) { return a[^1]; }")]
    [InlineData("public static int F(ImmutableArray<int> a, int k) { Spec.Requires(!a.IsDefault && k >= 0, \"x\"); return a[^k]; }")]
    [InlineData("public static int F(ImmutableList<int> l, int k) { Spec.Requires(l is not null && k >= 0, \"x\"); return l[^k]; }")]
    [InlineData("public static int F(ReadOnlySpan<int> s) { return s[^1]; }")]
    [InlineData("public static int F(ReadOnlySpan<int> s, Range r) { return s[r].Length; }")]
    [InlineData("public static int F(int k) { Index i = ^k; return i.Value; }")]
    [InlineData("public static Index F(int k) { return k; }")]
    public async Task AnOutOfRangeIndexOrRange_IsRefuted(string member)
    {
        AssertRejected(await RunAsync(member), "VER102");
    }

    [Fact]
    public async Task AnIndexIsAnIntFromTheStart_AndNotFromTheEnd()
    {
        AssertProved(await RunAsync("""
            public static int Offset(int n)
            {
                Spec.Requires(n >= 2 && n <= 100, "A length.");
                Spec.Ensures<int>(r => r == n - 2, "^2 of n items.");
                Index i = ^2;
                return i.GetOffset(n);
            }

            public static bool Flags(int k)
            {
                Spec.Requires(k >= 0, "A distance.");
                Spec.Ensures<bool>(r => r, "From the end, and not.");
                Index end = ^k;
                Index start = k;
                return end.IsFromEnd && !start.IsFromEnd && end.Value == k && start.Value == k && !end.Equals(start);
            }

            public static int Cut(ImmutableArray<int> a)
            {
                Spec.Requires(!a.IsDefault && a.Length == 5, "Five items.");
                Spec.Ensures<int>(r => r == 3, "1..^1.");
                Range middle = 1..^1;
                return a[middle].Length;
            }
            """));
        AssertRejected(await RunAsync("""
            public static int Offset(int n)
            {
                Spec.Requires(n >= 2 && n <= 100, "A length.");
                Spec.Ensures<int>(r => r == n - 1, "Wrong: ^2 is n - 2.");
                Index i = ^2;
                return i.GetOffset(n);
            }
            """), "VER102");
    }

    [Theory]
    [InlineData("")]
    [InlineData("[UncheckedArithmetic]")]
    [InlineData("[CheckedArithmetic]")]
    public async Task GetOffsetFromTheEnd_WrapsTo32Bits_ForANegativeLength(string mode)
    {
        string Method(string post, string pre) => $$"""
            public static int F(int length)
            {
                Spec.Requires({{pre}}, "x");
                Spec.Ensures<int>(r => {{post}}, "x");
                return Index.FromEnd(1).GetOffset(length);
            }
            """;

        AssertRejected(await RunAsync(Method("r < 0", "length < 0"), attributes: mode), "VER102");
        AssertRejected(await RunAsync(Method("r < 0", "length == int.MinValue"), attributes: mode), "VER102");
        AssertRejected(await RunAsync(Method("r == length - 1L", "length == int.MinValue"), attributes: mode), "VER102");
        AssertProved(await RunAsync(Method("r == int.MaxValue", "length == int.MinValue"), attributes: mode));
        AssertProved(await RunAsync(Method("r == length - 1", "length >= 0 && length <= 100"), attributes: mode));
        AssertProved(await RunAsync(Method("r >= 0 && r < length", "length >= 1 && length <= 100"), attributes: mode));
    }

    // ---- what is refused

    [Fact]
    public async Task EqualityOnASpan_AndOnAMemoryField_IsRefused()
    {
        AssertRejected(await RunAsync("public static bool F(ReadOnlySpan<int> a, ReadOnlySpan<int> b) => a == b;"), "VER006");
        AssertRejected(await RunAsync("public static bool F(Holder a, Holder b) => a == b;", gatekeeper: false), "VER101");
    }

    [Theory]
    [InlineData("public static int F(int[] a) { ReadOnlySpan<int> s = a; return s.Length; }")]
    [InlineData("public static int F(ReadOnlySpan<char> s) { var t = 0; foreach (var x in s) { Spec.LoopInvariant(t >= 0 && t <= s.Length, \"x\"); t += x & 1; } return t; }")]
    [InlineData("public static string F(ReadOnlySpan<char> s) => s.ToString();")]
    [InlineData("public static bool F(ReadOnlySpan<int> s, ReadOnlySpan<int> t) => s.SequenceEqual(t);")]
    [InlineData("public static int F(ReadOnlySpan<int> s) => s.IndexOf(1);")]
    [InlineData("public static int F(string s) => s.AsSpan(^1).Length;")]
    [InlineData("public static int F(ImmutableArray<int> a) => a.AsSpan(1, 2).Length;")]
    [InlineData("public static string F(Index i) => i.ToString();")]
    public async Task AMemberOrConversionTheModelLeavesOut_IsRefused(string member)
    {
        var d = await RunAsync(member);
        Assert.True(d.Any(x => x.Id is "VER006" or "VER101" or "VER002" && x.Severity >= DiagnosticSeverity.Warning), Show(d));
    }

    [Fact]
    public async Task ASpanOfAString_FlowsIntoACallee_WithItsContract()
    {
        AssertProved(await RunAsync("""
            public static int Count(ReadOnlySpan<char> s)
            {
                Spec.Ensures(Spec.Result<int>() == s.Length, "Its length.");
                return s.Length;
            }

            public static bool Trimmed(string? text)
            {
                Spec.Requires(text != null && text.Length >= 3, "Three chars.");
                Spec.Ensures<bool>(r => r, "One char shorter.");
                return Count(text.AsSpan(1)) == text.Length - 1;
            }
            """));
        AssertRejected(await RunAsync("""
            public static int Skip(ReadOnlySpan<char> s)
            {
                Spec.Requires(s.Length >= 1, "A char.");
                return s.Length - 1;
            }

            public static int Run(string? text)
            {
                Spec.Requires(text != null, "A string.");
                return Skip(text);
            }
            """), "VER102");
    }

    [Fact]
    public async Task ALoopOverASpan_WithAShrinkingMeasure_IsProved()
    {
        AssertProved(await RunAsync("""
            public static int CountDigits(string? text)
            {
                Spec.Requires(text != null && text.Length <= 100, "A short string.");
                Spec.Ensures<int>(r => r >= 0 && r <= text.Length, "At most one per char.");
                ReadOnlySpan<char> rest = text.AsSpan();
                var n = 0;
                while (!rest.IsEmpty)
                {
                    Spec.LoopInvariant(n >= 0 && n + rest.Length <= text.Length, "Counted, and what is left.");
                    Spec.Decreases(rest.Length, "The span shrinks.");
                    if (rest[0] >= '0' && rest[0] <= '9') n++;
                    rest = rest[1..];
                }
                return n;
            }
            """));
    }

    [Fact]
    public async Task AForeachOverASpanOfInt_IsASequenceLoop()
    {
        AssertProved(await RunAsync("""
            public static int AnyPositive(ReadOnlySpan<int> s)
            {
                Spec.Ensures(Spec.Result<int>() >= 0 && Spec.Result<int>() <= 1, "A flag.");
                var t = 0;
                foreach (var x in s)
                {
                    Spec.LoopInvariant(t >= 0 && t <= 1, "A flag.");
                    if (x > 0) t = 1;
                }
                return t;
            }
            """));
    }

    [Fact]
    public async Task ASpanParameter_CrossesAnAssemblyBoundary_WithItsContract()
    {
        var libRef = AnalyzerTestHarness.CompileLibraryReference("""
            #nullable enable
            using System;
            using Verifiable.Contracts;

            namespace Lib;

            [Verifiable]
            public static class Text
            {
                public static int Size(ReadOnlySpan<char> s)
                {
                    Spec.Ensures(Spec.Result<int>() == s.Length, "Its length.");
                    return s.Length;
                }

                public static char First(ReadOnlySpan<char> s)
                {
                    Spec.Requires(s.Length >= 1, "A char.");
                    return s[0];
                }
            }
            """, "SpanLib");

        const string consumer = """
            #nullable enable
            using System;
            using Verifiable.Contracts;

            namespace Consumer;

            [Verifiable]
            public static class Use
            {
                public static bool Good(string? t)
                {
                    Spec.Requires(t != null && t.Length >= 2, "Two chars.");
                    Spec.Ensures<bool>(r => r, "One fewer.");
                    return Lib.Text.Size(t.AsSpan(1)) == t.Length - 1;
                }

                public static char Bad(string? t)
                {
                    Spec.Requires(t != null, "A string.");
                    return Lib.Text.First(t);
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeWithReferencesAsync(consumer, [libRef], null, null, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104");
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Any(d => d.Id == "VER102" && d.GetMessage().Contains("Bad")), string.Join("\n", diags.Select(d => d.ToString())));
        Assert.DoesNotContain(errors, d => d.GetMessage().Contains("Good"));
    }
}
