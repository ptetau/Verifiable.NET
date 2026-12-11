using System;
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
/// #271: a read of a user-written indexer binds its arguments to the getter's parameters, as a method call does, so the
/// getter's contract and body read them. Before, the arguments were dropped: a contract that read one was refused
/// (VER101, "The parameter 's' of 'get_Item' has no value where it is read here"), and the arguments of an indexer with
/// more than one parameter were not even lowered, so a null for a non-nullable parameter and a division by zero in an
/// argument were proved (<c>Null</c> and <c>Divide</c> below: both throw at run time).
/// </summary>
public class IndexerArgumentTests
{
    private const string Types = """
        [Verifiable] public sealed record Square(int Size) { public int Seven() => 7; }
        [Verifiable] public sealed record Grid(int N)
        {
            public int this[Square s] { get { Spec.Ensures<int>(r => r == s.Size, "The size of the square."); return s.Size; } }
            public int this[int i, int j] { get { Spec.Requires(i >= 0 && i < 100 && j >= 0 && j < 100, "Small."); Spec.Ensures<int>(r => r == i + j, "The sum."); return i + j; } }
            public int this[Square a, long j] { get { Spec.Ensures<int>(r => r == 7, "Seven."); return a.Seven(); } }
            public int this[short k] => k + N;
            public int this[byte k] { get => k * 2; }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> Analyze(string app) =>
        AnalyzerTestHarness.AnalyzeWithReferencesAsync($$"""
            using Verifiable.Contracts;
            {{Types}}
            [Verifiable] public static class App
            {
            {{app}}
            }
            """, extraReferences: null, buildProperties: null, extraGenerators: null, [new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()]);

    private static string Show(ImmutableArray<Diagnostic> diags) =>
        string.Join('\n', diags.Where(d => d.Id.StartsWith("VER", StringComparison.Ordinal) || string.Equals(d.Id, "AD0001", StringComparison.Ordinal))
            .Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Id} {d.Severity} L{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage(CultureInfo.InvariantCulture).Split('\n')[0]}")));

    private static bool IsErrorFor(Diagnostic d, string method) =>
        d.Severity == DiagnosticSeverity.Error &&
        (d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method} fails", StringComparison.Ordinal) ||
         d.GetMessage(CultureInfo.InvariantCulture).Contains($" {method}:", StringComparison.Ordinal));

    private static void AssertProved(ImmutableArray<Diagnostic> diags, IEnumerable<string> methods)
    {
        Assert.DoesNotContain(diags, d => d.Id is "AD0001" or "VER104" || d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal));
        foreach (var method in methods)
        {
            Assert.False(diags.Any(d => IsErrorFor(d, method)), $"{method} was refused:\n{Show(diags)}");
        }
    }

    private static void AssertRefuted(ImmutableArray<Diagnostic> diags, string method, string because)
    {
        Assert.True(diags.Any(d => d.Id == "VER102" && IsErrorFor(d, method) && d.GetMessage(CultureInfo.InvariantCulture).Contains(because, StringComparison.Ordinal)),
            $"{method} was not refuted for '{because}':\n{Show(diags)}");
    }

    [Fact]
    public async Task IndexerContract_ReadsItsArguments()
    {
        var diags = await Analyze("""
                public static int One(int n) { Spec.Requires(n > 0, "n"); Spec.Ensures<int>(r => r == n, "x"); return new Grid(1)[new Square(n)]; }
                public static int Two() { Spec.Ensures<int>(r => r == 7, "x"); return new Grid(1)[3, 4]; }
                public static int Named() { Spec.Ensures<int>(r => r == 7, "x"); return new Grid(1)[j: 4, i: 3]; }
                public static int Mixed(int n) { Spec.Requires(n > 0, "n"); Spec.Ensures<int>(r => r == 7, "x"); return new Grid(n)[new Square(n), 2L]; }
            """);
        AssertProved(diags, ["App.One", "App.Two", "App.Named", "App.Mixed"]);
        Assert.DoesNotContain(diags, d => d.Id == "VER101");
    }

    /// <summary>The controls: a wrong claim about what the indexer returns, and a precondition of the getter that fails.</summary>
    [Fact]
    public async Task IndexerContract_WrongClaimsAreRefuted()
    {
        var diags = await Analyze("""
                public static int One(int n) { Spec.Requires(n > 0, "n"); Spec.Ensures<int>(r => r == n + 1, "Wrong."); return new Grid(1)[new Square(n)]; }
                public static int Two() { Spec.Ensures<int>(r => r == 8, "Wrong."); return new Grid(1)[3, 4]; }
                public static int Swapped() { Spec.Ensures<int>(r => r == 3, "Wrong."); return new Grid(1)[j: 4, i: 3]; }
                public static int Range(int i) { Spec.Requires(i >= 0, "i"); Spec.Ensures<int>(r => r >= 0, "x"); return new Grid(1)[i, 4]; }
            """);
        AssertRefuted(diags, "App.One", "Wrong.");
        AssertRefuted(diags, "App.Two", "Wrong.");
        AssertRefuted(diags, "App.Swapped", "Wrong.");
        AssertRefuted(diags, "App.Range", "Small.");
    }

    /// <summary>An indexer's body (an expression body, a <c>get =&gt;</c>) is followed with its arguments bound, as a method's is.</summary>
    [Fact]
    public async Task IndexerBody_ReadsItsArguments()
    {
        var diags = await Analyze("""
                public static int Short() { Spec.Ensures<int>(r => r == 7, "x"); return new Grid(2)[(short)5]; }
                public static int Byte() { Spec.Ensures<int>(r => r == 10, "x"); return new Grid(2)[(byte)5]; }
                public static int ShortWrong() { Spec.Ensures<int>(r => r == 6, "Wrong."); return new Grid(2)[(short)5]; }
                public static int ByteWrong() { Spec.Ensures<int>(r => r == 5, "Wrong."); return new Grid(2)[(byte)5]; }
            """);
        AssertProved(diags, ["App.Short", "App.Byte"]);
        AssertRefuted(diags, "App.ShortWrong", "Wrong.");
        AssertRefuted(diags, "App.ByteWrong", "Wrong.");
    }

    /// <summary>
    /// Every argument of an indexer with more than one parameter is now lowered with its own checks: both of these were
    /// proved before, and throw (NullReferenceException in the getter, DivideByZeroException in the argument).
    /// </summary>
    [Fact]
    public async Task ArgumentsOfAnIndexerWithTwoParameters_AreChecked()
    {
        var diags = await Analyze("""
                public static int Null(int n) { Spec.Ensures<int>(r => r == 7, "x"); Square? q = n > 0 ? new Square(n) : null; return new Grid(1)[q!, 1L]; }
                public static int Divide(int x) { Spec.Ensures<int>(r => r == 7, "x"); return new Grid(1)[new Square(1), 10L / x]; }
                public static int Tested(int n) { Spec.Ensures<int>(r => r == 7, "x"); Square? q = n > 0 ? new Square(n) : null; return q is null ? 7 : new Grid(1)[q, 1L]; }
            """);
        AssertRefuted(diags, "App.Null", "the indexer of 'Grid'");
        Assert.True(diags.Any(d => d.Id == "VER102" && IsErrorFor(d, "App.Divide") && d.GetMessage(CultureInfo.InvariantCulture).Contains("DivisionByZero", StringComparison.Ordinal)),
            $"App.Divide was not refuted:\n{Show(diags)}");
        AssertProved(diags, ["App.Tested"]);
    }
}
