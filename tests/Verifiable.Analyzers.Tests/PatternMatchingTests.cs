using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Positional patterns on a record's compiler-written <c>Deconstruct</c>, and list patterns on <c>ImmutableArray&lt;T&gt;</c>,
/// <c>ImmutableList&lt;T&gt;</c>, <c>ReadOnlySpan&lt;T&gt;</c> and string (#203). Each is modelled as the compiler runs it, or refused.
/// </summary>
public class PatternMatchingTests
{
    private static async Task<Diagnostic[]> Analyze(string types, string body) =>
        (await AnalyzerTestHarness.AnalyzeAsync($$"""
            using System;
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            namespace Sample;
            {{types}}
            [Verifiable]
            public static class X
            {
                {{body}}
            }
            """, new VerifiableSmtAnalyzer())).ToArray();

    private static string Show(Diagnostic[] diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static void AssertProved(Diagnostic[] diags) =>
        Assert.True(diags.All(d => d.Severity != DiagnosticSeverity.Error), Show(diags));

    private static void AssertRefuted(Diagnostic[] diags, string text) =>
        Assert.True(diags.Any(d => d.Id == "VER102" && d.GetMessage().Contains(text)), Show(diags));

    private static void AssertRefused(Diagnostic[] diags, string text) =>
        Assert.True(diags.Any(d => d.Id == "VER101" && d.GetMessage().Contains(text)), Show(diags));

    // ----- Positional patterns -------------------------------------------------------------------------------------

    [Fact]
    public async Task RecordStructPositionalPattern_MatchesEachMember()
    {
        var diags = await Analyze("public readonly record struct P(int X, int Y);", """
            public static int M(P p)
            {
                Spec.Ensures<int>(r => r == (p.X == 0 && p.Y > 0 ? 1 : 0));
                return p is (0, > 0) ? 1 : 0;
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task RecordStructPositionalPattern_WrongOrder_IsRefuted()
    {
        var diags = await Analyze("public readonly record struct P(int X, int Y);", """
            public static int M(P p)
            {
                Spec.Ensures<int>(r => r == (p.Y == 0 && p.X > 0 ? 1 : 0));
                return p is (0, > 0) ? 1 : 0;
            }
            """);
        AssertRefuted(diags, "Postcondition");
    }

    [Fact]
    public async Task RecordClassPositionalPattern_NeverMatchesNull()
    {
        var diags = await Analyze("public sealed record R(int A, string B);", """
            public static bool M(R? r)
            {
                Spec.Ensures<bool>(b => b == (r != null && r.A == 1));
                return r is (1, _);
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task DerivedRecordPositionalPattern_ReadsMembersByParameterName()
    {
        // Derived(X, A, B) stores A and B (the base's) before X, but its Deconstruct gives (X, A, B).
        var diags = await Analyze("public record Base(int A, int B); public sealed record Derived(int X, int A, int B) : Base(A, B);", """
            public static bool M(Derived d)
            {
                Spec.Requires(d != null);
                Spec.Ensures<bool>(r => r == (d.X == 1 && d.B == 3));
                return d is (1, _, 3);
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task SwitchOnPositionalPatterns_IsCheckedForExhaustiveness()
    {
        var diags = await Analyze("public readonly record struct P(int X, int Y);", """
            public static int M(P p)
            {
            #pragma warning disable CS8509
                return p switch { (> 0, _) => 1, (< 0, _) => 2 };
            #pragma warning restore CS8509
            }
            """);
        AssertRefuted(diags, "SwitchExpressionException");
    }

    [Theory]
    [InlineData("public readonly record struct Q(int A, int B) { public void Deconstruct(out int b, out int a) { b = B; a = A; } }", "Q.Deconstruct")]
    [InlineData("public readonly record struct P(int A, int B); public static class PParts { public static void Deconstruct(this P p, out int b, out int a, out int z) { b = p.B; a = p.A; z = 0; } }", "PParts.Deconstruct")]
    public async Task HandWrittenDeconstruct_IsRefusedInAPattern(string types, string shown)
    {
        var pattern = shown.StartsWith("Q") ? "(1, _)" : "(1, _, _)";
        var type = shown.StartsWith("Q") ? "Q" : "P";
        var diags = await Analyze(types, $$"""
            public static bool M({{type}} q)
            {
                return q is {{pattern}};
            }
            """);
        AssertRefused(diags, $"calls '{shown}', which is not modelled");
    }

    [Fact]
    public async Task PatternOfADerivedType_IsATypeTest_AndRefused()
    {
        // `b is D { A: 1 }` holds only when b is a D: reading it as `b.A == 1` would prove the ensures below.
        var diags = await Analyze("public record Base(int A); public sealed record D(int A, int B) : Base(A);", """
            public static bool M(Base b)
            {
                Spec.Requires(b != null);
                Spec.Ensures<bool>(r => r == (b.A == 1));
                return b is D { A: 1 };
            }
            """);
        AssertRefused(diags, "Unsupported type pattern");
    }

    // ----- List patterns ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ListPatternSwitch_OnImmutableArray_IsExact()
    {
        var diags = await Analyze("", """
            public static long M(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault);
                Spec.Ensures<long>(r => r == (xs.Length == 0 ? 0 : xs.Length == 1 ? xs[0] : (long)xs[0] - xs[xs.Length - 1]));
                return xs switch
                {
                    [] => 0,
                    [var a] => a,
                    [var first, .., var last] => (long)first - last,
                };
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPattern_ItemsAfterTheSliceCountFromTheEnd()
    {
        var diags = await Analyze("", """
            public static long M(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 2);
                Spec.Ensures<long>(r => r == (long)xs[0] + xs[xs.Length - 1]);
                return xs is [var f, .., var l] ? (long)f + l : 0;
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPattern_SliceHoldsTheMiddleItems()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 3);
                Spec.Ensures<int>(r => r == xs[1]);
                return xs is [_, .. var mid, _] ? mid[0] : 0;
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPattern_SliceIsNotShifted_IsRefuted()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 3);
                Spec.Ensures<int>(r => r == xs[2]);
                return xs is [_, .. var mid, _] ? mid[0] : 0;
            }
            """);
        AssertRefuted(diags, "Postcondition");
    }

    [Fact]
    public async Task ListPatternSwitch_MissingCase_IsRefuted()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault);
            #pragma warning disable CS8509
                return xs switch { [] => 0, [var a] => a };
            #pragma warning restore CS8509
            }
            """);
        AssertRefuted(diags, "SwitchExpressionException");
    }

    [Fact]
    public async Task ListPattern_OnADefaultArray_Throws()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableArray<int> xs)
            {
                return xs switch { [] => 0, [_, ..] => 1 };
            }
            """);
        AssertRefuted(diags, "throws NullReferenceException on a default ImmutableArray");
    }

    [Fact]
    public async Task EmptySlicePattern_ReadsNothing_AndMatchesADefaultArray()
    {
        var diags = await Analyze("", """
            public static bool M(ImmutableArray<int> xs)
            {
                Spec.Ensures<bool>(r => r);
                return xs is [..];
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPatternAfterAnIsDefaultTest_IsChecked_UnderThatTest()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableArray<int> xs)
            {
                return xs is { IsDefault: false } and [var a, ..] ? a : 0;
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPatternSwitch_OnImmutableList_IsExhaustive()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableList<int> xs)
            {
                Spec.Ensures<int>(r => r == Math.Min(xs.Count, 2));
                return xs switch { [] => 0, [_] => 1, [_, _, ..] => 2 };
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPattern_OnAPossiblyNullImmutableList_DoesNotMatchNull()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableList<int>? xs)
            {
            #pragma warning disable CS8655
                return xs switch { [] => 0, [_, ..] => 1 };
            #pragma warning restore CS8655
            }
            """);
        AssertRefuted(diags, "SwitchExpressionException");
    }

    [Fact]
    public async Task ListPattern_OnAPossiblyNullImmutableList_WithANullArm_IsProved()
    {
        var diags = await Analyze("", """
            public static int M(ImmutableList<int>? xs)
            {
                Spec.Ensures<int>(r => r >= 0 && r <= 2);
                return xs switch { [] => 0, [_, ..] => 1, null => 2 };
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPatternSwitch_OnASpan_IsExact()
    {
        // A span cannot be captured by a lambda, so the postconditions use Spec.Result.
        var diags = await Analyze("", """
            public static int M(ReadOnlySpan<int> xs)
            {
                Spec.Ensures(Spec.Result<int>() == (xs.Length == 0 ? 0 : xs.Length == 1 ? xs[0] : xs[xs.Length - 1]));
                return xs switch { [] => 0, [var a] => a, [_, .., var z] => z };
            }
            """);
        AssertProved(diags);
    }

    [Theory]
    [InlineData("xs[1]", true)]
    [InlineData("xs[2]", false)]
    public async Task ListPattern_SliceOfASpan_HoldsTheMiddleItems(string expected, bool holds)
    {
        var diags = await Analyze("", $$"""
            public static int M(ReadOnlySpan<int> xs)
            {
                Spec.Requires(xs.Length >= 3);
                Spec.Ensures(Spec.Result<int>() == {{expected}});
                return xs is [_, .. var mid, _] ? mid[0] : -1;
            }
            """);
        if (holds) AssertProved(diags);
        else AssertRefuted(diags, "Postcondition");
    }

    [Fact]
    public async Task ListPatternSwitch_OnASpan_MissingCase_IsRefuted()
    {
        var diags = await Analyze("", """
            public static int M(ReadOnlySpan<int> xs)
            {
            #pragma warning disable CS8509
                return xs switch { [] => 0, [var a] => a };
            #pragma warning restore CS8509
            }
            """);
        AssertRefuted(diags, "SwitchExpressionException");
    }

    [Fact]
    public async Task ListPattern_OnAString_ReadsItsChars_AndItsSubstring()
    {
        var diags = await Analyze("", """
            public static bool Ends(string s)
            {
                Spec.Ensures<bool>(r => r == (s != null && s.Length >= 2 && s[0] == 'a' && s[s.Length - 1] == 'z'));
                return s is ['a', .., 'z'];
            }
            public static string Middle(string s)
            {
                Spec.Requires(s != null && s.Length >= 2);
                Spec.Ensures<string>(r => r == s.Substring(1, s.Length - 2));
                return s is [_, .. var m, _] ? m : "";
            }
            public static int First(ReadOnlySpan<char> cs)
            {
                Spec.Ensures(Spec.Result<int>() == (cs.Length > 0 && cs[0] == 'x' ? 1 : 0));
                return cs is ['x', ..] ? 1 : 0;
            }
            """);
        AssertProved(diags);
    }

    [Fact]
    public async Task ListPattern_OnAString_NeverMatchesNull_WhateverItsAnnotation()
    {
        // A string's annotation is trusted nowhere, and the compiler tests for null first: a null string matches no
        // list pattern, not even [..], so this switch throws for null.
        var diags = await Analyze("", """
            public static bool All(string s)
            {
                Spec.Ensures<bool>(r => r == (s != null));
                return s is [..];
            }
            public static int M(string s)
            {
            #pragma warning disable CS8655
                return s switch { [] => 0, [_, ..] => 1 };
            #pragma warning restore CS8655
            }
            """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error && d.GetMessage().Contains("of X.All"));
        AssertRefuted(diags, "SwitchExpressionException of X.M");
    }

    [Fact]
    public async Task ListPattern_OnAHandWrittenListType_IsRefused()
    {
        var diags = await Analyze("""
            public sealed class Bag
            {
                public int Length => 3;
                public int this[int i] => i;
            }
            """, """
            public static bool M(Bag b)
            {
                return b is [_, _, _];
            }
            """);
        AssertRefused(diags, "list pattern");
    }
}
