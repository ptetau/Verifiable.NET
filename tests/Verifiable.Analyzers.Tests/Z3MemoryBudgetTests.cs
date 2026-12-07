using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>Z3 gets a memory cap; passing it is a bounded VER103, never a proof and never a cached answer (#283).</summary>
public sealed class Z3MemoryBudgetTests : IDisposable
{
    private const int SmallCapMb = 64;

    // A model with a string far longer than 64 MB of Z3 memory allows.
    private const string MemoryHogScript = """
        (declare-const s String)
        (assert (> (str.len s) 100000000))
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "verifiable-memory-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort temp cleanup: say what was left behind.
            Console.Error.WriteLine($"Could not delete {_dir}: {ex.Message}");
        }
    }

    // The repro in #283: a call site whose model needs a long string.
    private const string IssueSource = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Lib
        {
            public static string Twice(string s) { Spec.Requires(s.Length <= 1000, "short"); return s + s; }
            public static string F1(string s) { Spec.Requires(Twice(s).Length >= 0, "t"); return s + s; }
            public static string G1(string s) => F1(s);
        }
        """;

    [Fact]
    public async Task IssueRepro_WithSmallCap_EndsInBoundedVer103WithClearMessage()
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.VerifiableZ3MemoryMB"] = SmallCapMb.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            IssueSource,
            props,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

        var messages = diags.Where(d => string.Equals(d.Id, "VER103", StringComparison.Ordinal))
            .Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.NotEmpty(messages);
        Assert.All(messages, m => Assert.DoesNotContain("Unexpected Z3 output", m, StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains($"Z3 ran out of its {SmallCapMb} MB memory budget", StringComparison.Ordinal));
    }

    [Fact]
    public void MemoryOut_IsUndecidedWithTheBudgetInTheMessage_AndTheNextQueryStillRuns()
    {
        var z3 = Z3SolverRunner.DiscoverZ3Path() ?? throw new InvalidOperationException("Z3 not found.");

        var result = Z3SolverRunner.RunUncached(z3, MemoryHogScript, timeoutMs: 30_000, memoryMb: SmallCapMb);

        Assert.Equal(SmtStatus.Unknown, result.Status);
        Assert.Equal(ObligationVerdict.Undecided, ProofKernel.Decide(result.Status));
        Assert.Contains($"Z3 ran out of its {SmallCapMb} MB memory budget", result.ErrorMessage, StringComparison.Ordinal);

        var next = Z3SolverRunner.RunUncached(z3, "(declare-const a Int)\n(assert (and (> a 0) (< a 0)))", timeoutMs: 30_000, memoryMb: SmallCapMb);
        Assert.Equal(SmtStatus.Unsat, next.Status);
    }

    [Fact]
    public void MemoryOut_IsNeverWrittenToTheDiskCache()
    {
        var script = $"; {Guid.NewGuid():N}\n" + MemoryHogScript;
        Z3SolverRunner.ClearMemoryCachesForTesting();

        var result = Z3SolverRunner.Execute(script, timeoutMs: 30_000, rlimit: 0, cacheDirectory: _dir, memoryMb: SmallCapMb);
        Assert.True(result.Status == SmtStatus.Unknown, $"{result.Status}: {result.ErrorMessage}");
        Assert.Contains("memory budget", result.ErrorMessage, StringComparison.Ordinal);

        var cached = Directory.Exists(_dir) ? Directory.GetFiles(_dir, "*.cache") : Array.Empty<string>();
        Assert.Empty(cached);

        var again = Z3SolverRunner.Execute(script, timeoutMs: 30_000, rlimit: 0, cacheDirectory: _dir, memoryMb: SmallCapMb);
        Assert.Equal(SmtStatus.Unknown, again.Status);
    }

    [Fact]
    public void MemoryCap_IsPartOfTheCacheKey()
    {
        var small = Z3SolverRunner.BuildHashInput("z3", string.Empty, 30_000, "(check-sat)", satEvalExprs: null, rlimit: 15_000_000, memoryMb: 64);
        var large = Z3SolverRunner.BuildHashInput("z3", string.Empty, 30_000, "(check-sat)", satEvalExprs: null, rlimit: 15_000_000, memoryMb: 2048);
        var smallNoRlimit = Z3SolverRunner.BuildHashInput("z3", string.Empty, 30_000, "(check-sat)", satEvalExprs: null, rlimit: 0, memoryMb: 64);
        var largeNoRlimit = Z3SolverRunner.BuildHashInput("z3", string.Empty, 30_000, "(check-sat)", satEvalExprs: null, rlimit: 0, memoryMb: 2048);

        Assert.False(string.Equals(small, large, StringComparison.Ordinal));
        Assert.False(string.Equals(smallNoRlimit, largeNoRlimit, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2048", 2048)]
    [InlineData("1", 1)]
    [InlineData("1048576", 1048576)]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("1048577", null)]
    [InlineData("lots", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ParseMemoryMb_AcceptsOnlyWholeMegabytesInRange(string? text, int? expected)
    {
        Assert.Equal(expected, VerifiableSmtAnalyzer.ParseMemoryMb(text));
    }

    [Fact]
    public void ResolveMemoryMb_PrefersExplicitThenThreadBudgetThenDefault()
    {
        try
        {
            Z3SolverRunner.MemoryBudgetMb = null;
            Assert.Equal(Z3SolverRunner.DefaultMemoryMb, Z3SolverRunner.ResolveMemoryMb(explicitMb: null));
            Z3SolverRunner.MemoryBudgetMb = 512;
            Assert.Equal(512, Z3SolverRunner.ResolveMemoryMb(explicitMb: null));
            Assert.Equal(64, Z3SolverRunner.ResolveMemoryMb(explicitMb: 64));
            Assert.Equal(512, Z3SolverRunner.ResolveMemoryMb(explicitMb: 0));
        }
        finally
        {
            Z3SolverRunner.MemoryBudgetMb = null;
        }
    }
}
