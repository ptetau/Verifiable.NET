using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// VER410 / VER411 (requirement R5): with the build option <c>VerifiableRequireOneAnswer</c>, a [Verifiable] method
/// whose contract allows two different results is an error, unless it is marked <c>[AnyValidResult]</c>.
/// The option is off by default.
/// </summary>
public sealed class OneAnswerAnalyzerTests
{
    private const string Source = """
        using Verifiable.Contracts;
        [Verifiable] public static class Rates
        {
            public static int Fixed(int n)
            {
                Spec.Requires(n >= 1 && n <= 30, "Short.");
                Spec.Ensures<int>(r => r == n * 100, "A night costs 100.");
                return n * 100;
            }

            public static int Weak(int n)
            {
                Spec.Requires(n >= 1 && n <= 30, "Short.");
                Spec.Ensures<int>(r => r >= n * 90 && r <= n * 100, "Within the band.");
                return n * 100;
            }

            [AnyValidResult("Any slot in range is fine.")]
            public static int AnySlot(int n)
            {
                Spec.Requires(n >= 1 && n <= 10, "Small.");
                Spec.Ensures<int>(r => r >= 0 && r < n, "A slot index.");
                return 0;
            }

            public static int NoPost(int n)
            {
                Spec.Requires(n >= 1 && n <= 10, "Small.");
                return n;
            }

            public static T Opaque<T>(T value)
            {
                Spec.Ensures<T>(r => r != null, "Not null.");
                return value;
            }
        }
        """;

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(string source, string? option)
    {
        var props = option is null ? null : new Dictionary<string, string> { ["VerifiableRequireOneAnswer"] = option };
        var diagnostics = await AnalyzerConfigTestHarness.AnalyzeAsync(
            [("Rates.cs", source)], null, null, props, new VerifiableSmtAnalyzer());
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("CS") && d.Severity == DiagnosticSeverity.Error);
        return diagnostics;
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("1")]
    public async Task OptionOn_OpenUnmarkedMethodIsAnErrorWithTheCounterexample(string option)
    {
        var diagnostics = await RunAsync(Source, option);
        var open = Assert.Single(diagnostics, d => d.Id == "VER410");
        Assert.Equal(DiagnosticSeverity.Error, open.Severity);
        var message = open.GetMessage();
        Assert.Contains("Rates.Weak", message);
        Assert.Contains("n = ", message);
        Assert.Contains("result 1 = ", message);
        Assert.Contains("result 2 = ", message);
        Assert.Contains("[AnyValidResult", message);
        Assert.Equal("Weak", Source.Substring(open.Location.SourceSpan.Start, open.Location.SourceSpan.Length));
    }

    [Fact]
    public async Task OptionOn_FixedMarkedAndNoContractMethodsAreQuiet()
    {
        var diagnostics = await RunAsync(Source, "true");
        var flagged = diagnostics.Where(d => d.Id is "VER410" or "VER411").Select(d => d.GetMessage()).ToList();
        Assert.DoesNotContain(flagged, m => m.Contains("Rates.Fixed") || m.Contains("Rates.AnySlot") || m.Contains("Rates.NoPost"));
    }

    [Fact]
    public async Task OptionOn_AResultThatCannotBeComparedIsAWarning()
    {
        var diagnostics = await RunAsync(Source, "true");
        var d = Assert.Single(diagnostics, x => x.Id == "VER411");
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Contains("Rates.Opaque", d.GetMessage());
    }

    [Fact]
    public async Task OptionOn_ACollectionResultIsComparedByItsItems()
    {
        // #202: two lists with the same items are one answer; a list whose second item is free is two.
        const string lists = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable] public static class Lists
            {
                public static ImmutableList<int> Pair(int a)
                {
                    Spec.Ensures<ImmutableList<int>>(r => r.Count == 2 && r[0] == a && r[1] == a, "Twice a.");
                    return ImmutableList.Create(a, a);
                }

                public static ImmutableArray<int> Loose(int a)
                {
                    Spec.Ensures<ImmutableArray<int>>(r => !r.IsDefault && r.Length == 2 && r[0] == a, "Starts with a.");
                    return ImmutableArray.Create(a, a);
                }
            }
            """;
        var diagnostics = await RunAsync(lists, "true");
        var open = Assert.Single(diagnostics, d => d.Id == "VER410");
        Assert.Contains("Lists.Loose", open.GetMessage());
        Assert.DoesNotContain(diagnostics, d => d.Id is "VER410" or "VER411" && d.GetMessage().Contains("Lists.Pair"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("")]
    public async Task OptionOffOrUnset_NothingIsReported(string? option)
    {
        var diagnostics = await RunAsync(Source, option);
        Assert.DoesNotContain(diagnostics, d => d.Id is "VER410" or "VER411");
    }

    [Fact]
    public async Task UnverifiedMethodsAreNotChecked()
    {
        var source = """
            using Verifiable.Contracts;
            public static class Plain
            {
                public static int Weak(int n)
                {
                    Spec.Ensures<int>(r => r >= 0, "Non-negative.");
                    return 0;
                }
            }
            """;
        var diagnostics = await RunAsync(source, "true");
        Assert.DoesNotContain(diagnostics, d => d.Id is "VER410" or "VER411");
    }

    /// <summary>
    /// #366: the model holds a delegate as opaque, so its sorts never reach the growing type, and the walk that looks for a
    /// collection in the result is the first to follow it. It overflowed, which ends the process.
    /// </summary>
    [Fact]
    public async Task OptionOn_AResultThatNamesATypeThatGrowsIsNotCalledOpen()
    {
        var diagnostics = await RunAsync("""
            #nullable enable
            using System;
            using Verifiable.Contracts;
            public sealed record Box<T>(T? Item);
            public sealed record Nest<T>(Nest<Box<T>>? Next, int N);
            public sealed record Holder(Func<Nest<int>>? Make, int N);
            [Verifiable] public static class Rates
            {
                public static Holder Weak()
                {
                    Spec.Ensures<Holder>(r => r.N > 0, "Positive.");
                    return new Holder(null, 1);
                }
            }
            """, "true");
        Assert.DoesNotContain(diagnostics, d => d.Id == "VER410");
        Assert.Single(diagnostics, d => d.Id == "VER411");
    }

    /// <summary>#366: a finite result type that doubles a pair at each step is not one that grows, so its gap stays proven.</summary>
    [Fact]
    public async Task OptionOn_ADoublingFiniteResultWithTwoAnswersIsOpen()
    {
        var steps = string.Join('\n', Enumerable.Range(0, 11).Select(i => string.Create(CultureInfo.InvariantCulture, $"public readonly record struct S{i}<T>(S{i + 1}<P<T, T>> Next);")));
        var diagnostics = await RunAsync($$"""
            #nullable enable
            using System;
            using Verifiable.Contracts;
            public readonly record struct P<TLeft, TRight>(TLeft Left, TRight Right);
            {{steps}}
            public readonly record struct S11<T>(T Value);
            public sealed record Holder(Func<P<int, S0<int>>>? Make, int N);
            [Verifiable] public static class Rates
            {
                public static Holder Weak()
                {
                    Spec.Ensures<Holder>(r => r.N > 0, "Positive.");
                    return new Holder(null, 1);
                }
            }
            """, "true");
        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER411", StringComparison.Ordinal));
        Assert.Single(diagnostics, d => string.Equals(d.Id, "VER410", StringComparison.Ordinal));
    }

    /// <summary>#366: a finite result type that holds one wide argument is not one that grows, so its gap stays proven.</summary>
    [Fact]
    public async Task OptionOn_AWideFiniteResultWithTwoAnswersIsOpen()
    {
        var deep = Enumerable.Range(0, 65).Aggregate("int", (inner, _) => $"Box<{inner}>");
        var diagnostics = await RunAsync($$"""
            #nullable enable
            using Verifiable.Contracts;
            public sealed record Box<T>(T Item);
            public sealed record Holder({{deep}}? Deep, int N);
            [Verifiable] public static class Rates
            {
                public static Box<Holder> Weak()
                {
                    Spec.Ensures<Box<Holder>>(r => r.Item.N > 0, "Positive.");
                    return new Box<Holder>(new Holder(null, 1));
                }
            }
            """, "true");
        Assert.Single(diagnostics, d => d.Id == "VER410");
    }
}
