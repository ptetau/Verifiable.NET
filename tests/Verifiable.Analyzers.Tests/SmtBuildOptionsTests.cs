using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Characterises how <see cref="VerifiableSmtAnalyzer"/> reads each MSBuild property (the exact accepted spellings,
/// the ranges, and what each one changes), so a change to how they are read cannot alter what the build proves.
/// </summary>
public sealed class SmtBuildOptionsTests
{
    private const string Prefix = "build_property.";

    private const string RefutedSource = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Probe
        {
            public static int Inc(int a)
            {
                Spec.Requires(a >= 1 && a <= 1000);
                Spec.Ensures<int>(r => r > 10);
                return a + 1;
            }
        }
        """;

    private static bool Sent(IEnumerable<string> lines, string line) => lines.Contains(line, StringComparer.Ordinal);

    private static Task<System.Collections.Immutable.ImmutableArray<Diagnostic>> RunAsync(string source, IReadOnlyDictionary<string, string>? props) =>
        AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, props, new VerifiableSmtAnalyzer());

    // ---- The spellings a boolean property accepts: "1", or "true" in any case; nothing else ----

    public static TheoryData<string, bool> BooleanSpellings => new()
    {
        { "1", true },
        { "true", true },
        { "TRUE", true },
        { "True", true },
        { "yes", false },
        { "on", false },
        { "0", false },
        { "false", false },
        { "", false },
        { " true", false },
        { "true ", false },
        { "11", false },
    };

    private const string ClosedEnumSource = """
        using Verifiable.Contracts;

        namespace Sample;

        public enum OrderStatus { Draft = 0, Submitted = 1, Cancelled = 2 }

        [Verifiable]
        public static class StatusRules
        {
            public static bool IsActive(OrderStatus s) => s == OrderStatus.Draft || s == OrderStatus.Submitted;
            public static bool IsClosed(OrderStatus s) => s == OrderStatus.Cancelled;

            public static bool CheckPartition(OrderStatus s)
            {
                Spec.Ensures<bool>(r => r);
                return IsActive(s) != IsClosed(s);
            }
        }
        """;

    [Theory]
    [MemberData(nameof(BooleanSpellings))]
    public async Task VerifiableClosedEnums_AcceptsOneAndTrueInAnyCase(string value, bool on)
    {
        var diags = await RunAsync(ClosedEnumSource, new Dictionary<string, string>(StringComparer.Ordinal) { [Prefix + "VerifiableClosedEnums"] = value });

        // Closed enums prove the partition; open ones refute it.
        Assert.Equal(!on, diags.Any(d => d.Id == "VER102"));
    }

    private const string NonDefaultSource = """
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace SampleOptionsNonDefault;

        [Verifiable]
        public static class GlobalArrayRules
        {
            public static int FirstOrZero(ImmutableArray<int> items) =>
                items.Length > 0 ? items[0] : 0;
        }
        """;

    private static bool FirstOrZeroRefuted(IEnumerable<Diagnostic> diags) =>
        diags.Any(d => d.Id == "VER102" && d.GetMessage(CultureInfo.InvariantCulture).Contains("of GlobalArrayRules.FirstOrZero fails:", StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(BooleanSpellings))]
    public async Task VerifiableNonDefaultImmutableArrays_AcceptsOneAndTrueInAnyCase(string value, bool on)
    {
        var diags = await RunAsync(NonDefaultSource, new Dictionary<string, string>(StringComparer.Ordinal) { [Prefix + "VerifiableNonDefaultImmutableArrays"] = value });

        Assert.Equal(!on, FirstOrZeroRefuted(diags));
    }

    [Theory]
    [InlineData("true", "false", false)] // a per-file setting overrides the project one, in both directions
    [InlineData("false", "true", true)]
    [InlineData("false", "1", true)]
    [InlineData("false", "TRUE", true)]
    [InlineData("true", "0", false)]
    [InlineData("true", "yes", false)] // a per-file value that is not "1" or "true" turns it off
    [InlineData("true", "", true)] // an empty per-file value is ignored
    [InlineData("true", "  ", true)] // so is a blank one
    public async Task PerFileNonDefaultSetting_OverridesTheProjectSetting_OnlyWhenItHasText(string project, string perFile, bool on)
    {
        var diags = await RunAsync(NonDefaultSource, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Prefix + "VerifiableNonDefaultImmutableArrays"] = project,
            ["verifiable.non_default_immutable_arrays"] = perFile
        });

        Assert.Equal(!on, FirstOrZeroRefuted(diags));
    }

    private const string OneAnswerSource = """
        using Verifiable.Contracts;
        [Verifiable] public static class Rates
        {
            public static int Weak(int n)
            {
                Spec.Requires(n >= 1 && n <= 30, "Short.");
                Spec.Ensures<int>(r => r >= n * 90 && r <= n * 100, "Within the band.");
                return n * 100;
            }
        }
        """;

    [Theory]
    [MemberData(nameof(BooleanSpellings))]
    public async Task VerifiableRequireOneAnswer_AcceptsOneAndTrueInAnyCase(string value, bool on)
    {
        var diags = await RunAsync(OneAnswerSource, new Dictionary<string, string>(StringComparer.Ordinal) { [Prefix + "VerifiableRequireOneAnswer"] = value });

        Assert.Equal(on, diags.Any(d => d.Id == "VER410"));
    }

    [Theory]
    [MemberData(nameof(BooleanSpellings))]
    public async Task VerifiableAllowMissingZ3_AcceptsOneAndTrueInAnyCase(string value, bool on)
    {
        Z3SolverRunner.SimulateMissingSolver.Value = true;
        try
        {
            var diags = await RunAsync(RefutedSource, new Dictionary<string, string>(StringComparer.Ordinal) { [Prefix + "VerifiableAllowMissingZ3"] = value });

            var missing = Assert.Single(diags, d => d.Id == "VER104");
            Assert.Equal(on ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error, missing.Severity);
        }
        finally
        {
            Z3SolverRunner.SimulateMissingSolver.Value = false;
        }
    }

    // ---- Design-time cache-only proving: DesignTimeBuild is a boolean; VerifiableIdeLiveProving is "cache-only" in any case ----

    /// <summary>Whether a design-time build with these settings skipped the solver (a cache miss reports nothing).</summary>
    private static async Task<bool> SkippedSolverAsync(string designTime, string? ideLiveProving)
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "verifiable-options-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = RefutedSource.Replace("r > 10", "r > 10 && " + (1 + new Random().Next(1, 1_000_000)).ToString(CultureInfo.InvariantCulture) + " > 0", StringComparison.Ordinal);
            var props = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Prefix + "DesignTimeBuild"] = designTime,
                [Prefix + "VerifiableCacheDir"] = cacheDir,
            };
            if (ideLiveProving is not null) props[Prefix + "VerifiableIdeLiveProving"] = ideLiveProving;
            var diags = await RunAsync(source, props).ConfigureAwait(false);
            return !diags.Any(d => d.Id == "VER102");
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(BooleanSpellings))]
    public async Task DesignTimeBuild_AcceptsOneAndTrueInAnyCase(string value, bool on) =>
        Assert.Equal(on, await SkippedSolverAsync(value, "cache-only"));

    [Theory]
    [InlineData("cache-only", true)]
    [InlineData("CACHE-ONLY", true)]
    [InlineData("Cache-Only", true)]
    [InlineData("cache_only", false)]
    [InlineData("cacheonly", false)]
    [InlineData("on", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task VerifiableIdeLiveProving_CacheOnly_IsCaseInsensitive_AndNeedsADesignTimeBuild(string? value, bool on) =>
        Assert.Equal(on, await SkippedSolverAsync("true", value));

    // ---- Solver settings: VerifiableZ3Path, VerifiableZ3TimeoutMs, VerifiableZ3Rlimit ----

    /// <summary>A stand-in solver that records everything sent to it, then runs the real one.</summary>
    private sealed class RecordingSolver : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("verifiable-options-solver-").FullName;

        public RecordingSolver()
        {
            var real = Z3SolverRunner.DiscoverZ3Path();
            Assert.NotNull(real);
            Path = System.IO.Path.Combine(_dir, "recording-z3.sh");
            Log = System.IO.Path.Combine(_dir, "stdin.txt");
            File.WriteAllText(Path, $"""
                #!/bin/sh
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> "{Log}"
                  printf '%s\n' "$line"
                done | "{real}" "$@"
                """.Replace("\r\n", "\n"));
            File.WriteAllText(Log, string.Empty);
        }

        public string Path { get; }

        public string Log { get; }

        public string[] Lines => File.ReadAllLines(Log);

        public string CacheDir => System.IO.Path.Combine(_dir, "cache");

        public void Dispose() => Directory.Delete(_dir, recursive: true);
    }

    private static async Task<(string[] Sent, Diagnostic[] Diags)> RunWithRecordingSolverAsync(
        Func<RecordingSolver, Dictionary<string, string>> properties)
    {
        using var solver = new RecordingSolver();
        var props = properties(solver);
        props[Prefix + "VerifiableCacheDir"] = solver.CacheDir;
        var diags = await RunAsync(RefutedSource, props).ConfigureAwait(false);
        return (solver.Lines, diags.ToArray());
    }

    [Fact]
    public async Task VerifiableZ3Path_NamesTheSolverTheBuildUses()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in solver is a shell script

        var (sent, diags) = await RunWithRecordingSolverAsync(s => new(StringComparer.Ordinal) { [Prefix + "VerifiableZ3Path"] = s.Path });

        Assert.True(Sent(sent, "(set-option :model true)"));
        Assert.Contains(diags, d => d.Id == "VER102");
    }

    [Theory]
    [InlineData("1", "1")]
    [InlineData("1234", "1234")]
    [InlineData("600000", "600000")]
    [InlineData("0", null)] // below the range
    [InlineData("600001", null)] // above it
    [InlineData("-5", null)]
    [InlineData("+7777", null)]
    [InlineData(" 7777", null)]
    [InlineData("7777.0", null)]
    [InlineData("7777ms", null)]
    [InlineData("", null)]
    public async Task VerifiableZ3TimeoutMs_IsUsedOnlyInsideOneToSixHundredThousand(string value, string? used)
    {
        if (OperatingSystem.IsWindows()) return;

        var (sent, _) = await RunWithRecordingSolverAsync(s => new(StringComparer.Ordinal)
        {
            [Prefix + "VerifiableZ3Path"] = s.Path,
            [Prefix + "VerifiableZ3TimeoutMs"] = value
        });

        var timeouts = sent.Where(l => l.StartsWith("(set-option :timeout ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(timeouts);
        if (used is not null)
        {
            Assert.True(Sent(timeouts, $"(set-option :timeout {used})"));
        }
        else
        {
            Assert.DoesNotContain(timeouts, t => t is "(set-option :timeout 1)" or "(set-option :timeout 1234)" or "(set-option :timeout 600000)");
            Assert.DoesNotContain(timeouts, t => t.Contains("7777", StringComparison.Ordinal) || t.Contains("600001", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("4321", "4321")]
    [InlineData("-1", null)]
    [InlineData("+4321", null)]
    [InlineData(" 4321", null)]
    [InlineData("4321.5", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    public async Task VerifiableZ3Rlimit_IsUsedWhenItIsANonNegativeWholeNumber(string value, string? used)
    {
        if (OperatingSystem.IsWindows()) return;

        var (sent, _) = await RunWithRecordingSolverAsync(s => new(StringComparer.Ordinal)
        {
            [Prefix + "VerifiableZ3Path"] = s.Path,
            [Prefix + "VerifiableZ3Rlimit"] = value
        });

        var rlimits = sent.Where(l => l.StartsWith("(set-option :rlimit ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(rlimits);
        if (used is not null)
        {
            Assert.True(Sent(rlimits, $"(set-option :rlimit {used})"));
        }
        else
        {
            Assert.DoesNotContain(rlimits, r => r.Contains("4321", StringComparison.Ordinal));
            Assert.False(Sent(sent, "(set-option :rlimit 0)"));
        }
    }

    // ---- Scope: VerifiableScope, and the scope a query passes in ----

    private const string TwoClassSource = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Ledger
        {
            public static int Bad(int x) { Spec.Ensures<int>(r => r == x + 1, "wrong"); return x; }
        }

        [Verifiable]
        public static class Other
        {
            public static int Same(int x) { Spec.Ensures<int>(r => r == x, "same"); return x; }
        }
        """;

    [Theory]
    [InlineData("Other", false)]
    [InlineData("Ledger", true)]
    [InlineData("Ledger.Bad", true)]
    [InlineData("Other;Ledger", true)]
    [InlineData("", true)]
    public async Task VerifiableScope_ProvesOnlyTheMethodsItNames(string scope, bool ledgerProved)
    {
        var diags = await RunAsync(TwoClassSource, new Dictionary<string, string>(StringComparer.Ordinal) { [Prefix + "VerifiableScope"] = scope });

        Assert.Equal(ledgerProved, diags.Any(d => d.Id == "VER102" && d.GetMessage(CultureInfo.InvariantCulture).Contains("Ledger.Bad", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AQueryScope_WinsOverTheVerifiableScopeProperty()
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal) { [Prefix + "VerifiableScope"] = "Other" };
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(TwoClassSource, props, new VerifiableSmtAnalyzer(["Ledger"]));

        Assert.Contains(diags, d => d.Id == "VER102" && d.GetMessage(CultureInfo.InvariantCulture).Contains("Ledger.Bad", StringComparison.Ordinal));
    }

    // ---- The solver-missing error is once per compilation, not once per process ----

    [Fact]
    public async Task MissingSolver_IsReportedOncePerCompilation_NotOncePerProcess()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Many
            {
                public static int A(int x) { Spec.Ensures<int>(r => r == x, "a"); return x; }
                public static int B(int x) { Spec.Ensures<int>(r => r == x, "b"); return x; }
                public static int C(int x) { Spec.Ensures<int>(r => r == x, "c"); return x; }
            }
            """;

        Z3SolverRunner.SimulateMissingSolver.Value = true;
        try
        {
            for (var run = 0; run < 3; run++)
            {
                var diags = await RunAsync(source, null);
                Assert.Single(diags, d => d.Id == "VER104");
            }

            var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => RunAsync(source, null))));
            Assert.All(concurrent, diags => Assert.Single(diags, d => d.Id == "VER104"));
        }
        finally
        {
            Z3SolverRunner.SimulateMissingSolver.Value = false;
        }
    }
}

/// <summary>
/// Settings that reach process-wide state (the VERIFIABLE_AGENT variable, the solver's stall wait), so they run alone.
/// </summary>
[CollectionDefinition(nameof(SmtBuildOptionsProcessGlobalTests), DisableParallelization = true)]
public sealed class SmtBuildOptionsProcessGlobalGroup;

[Collection(nameof(SmtBuildOptionsProcessGlobalTests))]
public sealed class SmtBuildOptionsProcessGlobalTests
{
    private const string RefutedSource = """
        using Verifiable.Contracts;

        [Verifiable]
        public static class Probe
        {
            public static int Inc(int a)
            {
                Spec.Requires(a >= 1 && a <= 1000);
                Spec.Ensures<int>(r => r > 10);
                return a + 1;
            }
        }
        """;

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("yes", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    public async Task VerifiableAgentVariable_AcceptsOneAndTrueInAnyCase(string value, bool on)
    {
        var before = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT");
        Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", value);
        try
        {
            var diags = await AnalyzerTestHarness.AnalyzeAsync(RefutedSource, new VerifiableSmtAnalyzer());

            var refuted = Assert.Single(diags, d => d.Id == "VER102");
            Assert.Equal(on, refuted.GetMessage(CultureInfo.InvariantCulture).Contains("<verifiable-counterexample>", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", before);
        }
    }

    // The build property is read beside the VERIFIABLE_AGENT variable, which CI sets for the whole run: clear it here.
    [Theory]
    [MemberData(nameof(SmtBuildOptionsTests.BooleanSpellings), MemberType = typeof(SmtBuildOptionsTests))]
    public async Task VerifiableAgent_AcceptsOneAndTrueInAnyCase(string value, bool on)
    {
        var before = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT");
        Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", null);
        try
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.VerifiableAgent"] = value };
            var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(RefutedSource, props, new VerifiableSmtAnalyzer());

            var refuted = Assert.Single(diags, d => d.Id == "VER102");
            Assert.Equal(on, refuted.GetMessage(CultureInfo.InvariantCulture).Contains("<verifiable-counterexample>", StringComparison.Ordinal));
        }
        finally
        {
            Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", before);
        }
    }

    [Fact]
    public async Task AnAgentVariableThatIsOff_DoesNotSwitchOffTheBuildProperty()
    {
        var before = Environment.GetEnvironmentVariable("VERIFIABLE_AGENT");
        Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", "0");
        try
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.VerifiableAgent"] = "true" };
            var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(RefutedSource, props, new VerifiableSmtAnalyzer());

            var refuted = Assert.Single(diags, d => d.Id == "VER102");
            Assert.Contains("<verifiable-counterexample>", refuted.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VERIFIABLE_AGENT", before);
        }
    }

    /// <summary>A hard query under a 1 ms wall-clock budget and no step budget: Z3 stops on the clock.</summary>
    [Fact]
    public async Task AWallClockTimeout_IsAnUndecidedObligation_NotAProof()
    {
        const string source = """
            using Verifiable.Contracts;

            [Verifiable]
            public static class Calc
            {
                public static double NonLinear(double x, double y)
                {
                    Spec.Requires(x > 1.0 && x < 10.0 && y > 1.0 && y < 10.0, "bounded");
                    Spec.Ensures<double>(r => r != 3.141592653589793, "not pi");
                    return (x * y) + (x / y);
                }
            }
            """;
        var props = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["build_property.VerifiableZ3TimeoutMs"] = "1",
            ["build_property.VerifiableZ3Rlimit"] = "0",
        };

        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(source, props, new VerifiableSmtAnalyzer());

        var undecided = Assert.Single(diags, d => d.Id == "VER103");
        Assert.Contains("Calc.NonLinear", undecided.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(diags, d => d.Id == "VER102");
    }
}
