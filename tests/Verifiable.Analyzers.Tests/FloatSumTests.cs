using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Issue #199: <c>Spec.Sum</c> over <c>double</c> and <c>float</c> adds the terms one at a time from +0.0 with <c>fp.add</c>
/// (round to nearest-even), in increasing index order, as a loop <c>total += term(k)</c> does. It never overflows or throws.
/// </summary>
public class FloatSumTests
{
    private static async Task<List<Diagnostic>> AnalyzeAsync(string methods)
    {
        var source = $$"""
            using System;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            [Verifiable]
            public static class A
            {
                {{methods}}
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "AD0001").ToList();
    }

    private static string Describe(IEnumerable<Diagnostic> diags) => string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage()));

    private static async Task AssertProvedAsync(string methods)
    {
        var errors = await AnalyzeAsync(methods);
        Assert.True(errors.Count == 0, Describe(errors));
    }

    private static async Task<List<string>> RefutedAsync(string methods)
    {
        var errors = await AnalyzeAsync(methods);
        var other = errors.Where(d => d.Id != "VER102").ToList();
        Assert.True(other.Count == 0, Describe(other));
        Assert.NotEmpty(errors);
        return errors.Select(d => d.GetMessage()).ToList();
    }

    [Fact]
    public async Task DoubleLoop_TotalIsTheSum()
    {
        await AssertProvedAsync("""
            public static double Total(ImmutableArray<double> xs)
            {
                Spec.Requires(!xs.IsDefault, "set");
                Spec.Ensures<double>(r => r == Spec.Sum(0, xs.Length, k => xs[k]) || double.IsNaN(r), "the total");
                var total = 0.0;
                for (var i = 0; i < xs.Length; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= xs.Length && (total == Spec.Sum(0, i, k => xs[k]) || (double.IsNaN(total) && double.IsNaN(Spec.Sum(0, i, k => xs[k])))), "running total");
                    Spec.Decreases(xs.Length - i, "i goes up");
                    total += xs[i];
                }
                return total;
            }
            public static float TotalF(ImmutableArray<float> xs)
            {
                Spec.Requires(!xs.IsDefault, "set");
                Spec.Ensures<float>(r => r.Equals(Spec.Sum(0, xs.Length, k => xs[k])), "the total");
                var total = 0f;
                for (var i = 0; i < xs.Length; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= xs.Length && total.Equals(Spec.Sum(0, i, k => xs[k])), "running total");
                    Spec.Decreases(xs.Length - i, "i goes up");
                    total += xs[i];
                }
                return total;
            }
            """);
    }

    [Fact]
    public async Task Sum_StartsAtPositiveZero_AddsInOrder_AndNeverThrows()
    {
        await AssertProvedAsync("""
            public static double Empty()
            {
                Spec.Ensures<double>(r => r == 0.0 && !double.IsNegative(r), "+0");
                return Spec.Sum(0, 0, k => (double)k);
            }
            public static double MinusZeros()
            {
                // +0.0 + -0.0 is +0.0: the sum of negative zeros is +0.
                Spec.Ensures<double>(r => r == 0.0 && !double.IsNegative(r), "+0");
                return Spec.Sum(0, 2, k => -0.0);
            }
            public static double Two(double a, double b)
            {
                Spec.Ensures<double>(r => r.Equals((0.0 + a) + b), "left to right");
                return Spec.Sum(0, 2, k => k == 0 ? a : b);
            }
            public static double Huge()
            {
                Spec.Ensures<double>(r => double.IsPositiveInfinity(r), "overflows to infinity, no exception");
                return Spec.Sum(0, 2, k => double.MaxValue);
            }
            public static float Single(float a)
            {
                Spec.Ensures<float>(r => r.Equals(0f + a), "one term");
                return Spec.Sum(0, 1, k => a);
            }
            """);
        // Not the other grouping, and not a sum that keeps -0.
        await RefutedAsync("""
            public static double Grouping()
            {
                // Left to right, each 1.0 is lost against 1e16: the sum is 1e16, not 1e16 + 2.
                Spec.Ensures<double>(r => r == 1e16 + (1.0 + 1.0), "right to left");
                return Spec.Sum(0, 3, k => k == 0 ? 1e16 : 1.0);
            }
            """);
        await RefutedAsync("""
            public static double KeepsMinusZero()
            {
                Spec.Ensures<double>(r => double.IsNegative(r), "-0");
                return Spec.Sum(0, 1, k => -0.0);
            }
            """);
    }

    [Fact]
    public async Task Sum_OfLibmCalls_Refused()
    {
        var errors = await AnalyzeAsync("""
            public static double Wave(int n)
            {
                Spec.Requires(n >= 0 && n <= 10, "small");
                Spec.Ensures<double>(r => r == Spec.Sum(0, n, k => Math.Sin(k)), "sum of sines");
                return 0.0;
            }
            """);
        Assert.Contains(errors, d => d.Id is "VER101" or "VER006");
    }

    [Fact]
    public void Runtime_Double_AddsLikeALoop()
    {
        double[] xs = [1e16, 1.0, 1.0, -1e16, double.NaN];
        Assert.Equal(0.0, Spec.Sum(0, 4, k => xs[k]));
        Assert.True(double.IsNaN(Spec.Sum(0, 5, k => xs[k])));
        Assert.Equal(0.0, Spec.Sum(3, 3, k => xs[k]));
        Assert.False(double.IsNegative(Spec.Sum(0, 2, k => -0.0)));
        Assert.True(double.IsPositiveInfinity(Spec.Sum(0, 2, k => double.MaxValue)));
        float[] fs = [16777216f, 1f, 1f];
        Assert.Equal(16777216f, Spec.Sum(0, fs.Length, k => fs[k]));
        var rng = new Random(199);
        for (var run = 0; run < 200; run++)
        {
            var n = rng.Next(0, 20);
            var ys = Enumerable.Range(0, n).Select(_ => (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-5, 15))).ToArray();
            var expected = 0.0;
            foreach (var y in ys) expected += y;
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(Spec.Sum(0, n, k => ys[k])));
        }
    }

    [Fact]
    public void UnsignedLongTerm_StillChoosesDecimal()
    {
        // The double and float overloads have a lower overload-resolution priority (C# 13), so a ulong term is still a decimal sum.
        ulong[] xs = [1UL, 2UL];
        decimal total = Spec.Sum(0, xs.Length, k => xs[k]);
        Assert.Equal(3m, total);
    }
}
