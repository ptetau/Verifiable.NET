using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

// These tests compare Z3SolverRunner.GetStats() before and after a call, and clear the shared memory caches. The counters
// are process-wide, so a test running in parallel that starts a solver changes them; run this class on its own.
[CollectionDefinition(nameof(Z3CancellationTests), DisableParallelization = true)]
public sealed class Z3SolverStatsCollection;

[Collection(nameof(Z3CancellationTests))]
public class Z3CancellationTests
{
    [Fact]
    public void PreCancelledToken_ThrowsOperationCanceledException_WithoutRunningSolver()
    {
        var before = Z3SolverRunner.GetStats();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var script = $"; {Guid.NewGuid():N}\n(declare-const x Int)\n(assert (> x 0))\n";
        Assert.Throws<OperationCanceledException>(() =>
            Z3SolverRunner.Execute(script, cancellationToken: cts.Token));

        var after = Z3SolverRunner.GetStats();
        Assert.Equal(before.SolverRuns, after.SolverRuns);
    }

    [Fact]
    public void CancellingSlowQueryMidFlight_ThrowsPromptly_AndLeavesPoolHealthy()
    {
        var z3Path = Z3SolverRunner.DiscoverZ3Path();
        Assert.NotNull(z3Path);

        // A 32-bit nonlinear Diophantine search keeps Z3 busy well past the cancellation window.
        var slowScript = $"; {Guid.NewGuid():N}\n" + """
            (declare-const a Int)
            (declare-const b Int)
            (declare-const c Int)
            (assert (> a 100))
            (assert (> b 100))
            (assert (> c 100))
            (assert (= (+ (* a a a) (* b b b)) (* c c c)))
            """;

        using var cts = new CancellationTokenSource(millisecondsDelay: 150);
        var sw = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Z3SolverRunner.RunUncached(z3Path!, slowScript, timeoutMs: 30_000, cancellationToken: cts.Token));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Cancellation took too long: {sw.Elapsed}");

        // Worker pool must remain usable for subsequent queries after cancelling an in-flight worker.
        var followUp = Z3SolverRunner.Execute($"; {Guid.NewGuid():N}\n(declare-const x Int)\n(assert (> x 5))\n(assert (< x 3))\n");
        Assert.Equal(SmtStatus.Unsat, followUp.Status);
    }

    [Fact]
    public void TypeRuleChecks_RecoversAfterCancellation_WithoutCachingException()
    {
        const string source = """
            using Verifiable.Contracts;

            namespace TypeCancelDemo;

            [Verifiable]
            public readonly record struct BoundedAmount(int Value)
            {
                [Invariant("Amount must be positive.")]
                public bool Positive => Value > 0;
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            "TypeRuleCancelProbe",
            [tree],
            AnalyzerTestHarness.CollectDefaultReferences(null),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var type = compilation.GetTypeByMetadataName("TypeCancelDemo.BoundedAmount")!;
        var checks = new TypeRuleChecks(compilation, scope: null, closedEnums: false, nonDefaultImmutableArrays: false, z3Path: null);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => checks.Outcome(type, cts.Token));

        var recovered = checks.Outcome(type, CancellationToken.None);
        Assert.NotNull(recovered);
        Assert.Equal(SmtStatus.Sat, recovered!.Status);
    }

    [Fact]
    public async Task DesignTimeCacheOnly_SkipsSolverOnMiss_ServesCacheHits_AndDoesNotPoisonRealBuild()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "verifiable-ide-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string uniqueId = "IdeCacheOnly_FailsRealBuild_SkipsDesignTimeMiss_8E19";
            var source = $$"""
                using Verifiable.Contracts;

                namespace IdeCacheTest;

                [Verifiable]
                public static class Billing_{{uniqueId}}
                {
                    public static int DoublePositive(int x)
                    {
                        Spec.Requires(x > 0, "positive input");
                        Spec.Ensures<int>(r => r < 0, "impossible negative result {{uniqueId}}");
                        return x + 1;
                    }
                }
                """;

            var cacheOnlyProps = new Dictionary<string, string>
            {
                ["build_property.DesignTimeBuild"] = "true",
                ["build_property.VerifiableIdeLiveProving"] = "cache-only",
                ["build_property.VerifiableCacheDir"] = cacheDir
            };

            // Clear memory caches and measure cache misses during DesignTimeBuild cache-only analysis.
            Z3SolverRunner.ClearMemoryCachesForTesting();
            var beforeMiss = Z3SolverRunner.GetStats();
            var ideMissDiags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, cacheOnlyProps, new VerifiableSmtAnalyzer());
            var afterMiss = Z3SolverRunner.GetStats();

            Assert.Equal(beforeMiss.SolverRuns, afterMiss.SolverRuns);
            Assert.DoesNotContain(ideMissDiags, d => d.Id is "VER102" or "VER103" or "VER105" or "VER106");

            // A full build with VerifiableIdeLiveProving=cache-only (DesignTimeBuild not true) must still run Z3 and report VER102.
            var realBuildProps = new Dictionary<string, string>
            {
                ["build_property.VerifiableIdeLiveProving"] = "cache-only",
                ["build_property.VerifiableCacheDir"] = cacheDir
            };
            var realDiags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, realBuildProps, new VerifiableSmtAnalyzer());
            Assert.Contains(realDiags, d => d.Id == "VER102");

            // Now that the full build populated the cache, a cache-only DesignTimeBuild surfaces cached VER102 without spawning Z3.
            Z3SolverRunner.ClearMemoryCachesForTesting();
            var beforeHit = Z3SolverRunner.GetStats();
            var ideHitDiags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, cacheOnlyProps, new VerifiableSmtAnalyzer());
            var afterHit = Z3SolverRunner.GetStats();

            Assert.Equal(beforeHit.SolverRuns, afterHit.SolverRuns);
            Assert.Contains(ideHitDiags, d => d.Id == "VER102");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                try { Directory.Delete(cacheDir, recursive: true); } catch { }
            }
        }
    }
}
