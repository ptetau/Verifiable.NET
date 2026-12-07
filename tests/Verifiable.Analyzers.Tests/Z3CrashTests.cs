using System;
using System.IO;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A Z3 that segfaults mid-query (Z3 5.3.3 does, on the int-blasting retry of some queries) is an undecided obligation, never a
/// proof and never an "Error" that a caller reads as a wrong verdict; the query keeps its other strategies (#294).
/// </summary>
public sealed class Z3CrashTests : IDisposable
{
    // Mixes Ints and bit-vectors, so the runner tries its int-blasting retry (smt.bv.solver=2).
    private const string MixedScript = "(declare-const a (_ BitVec 8))\n(assert (= (bv2int a) 3))";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "verifiable-crash-test-" + Guid.NewGuid().ToString("N"));

    public Z3CrashTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not delete {_dir}: {ex.Message}");
        }
    }

    // A stand-in for z3 -in that answers "unknown" to every check-sat, and dies with SIGSEGV on one when the script asked for crashOn.
    private string FakeZ3(string crashOn)
    {
        var path = Path.Combine(_dir, "fake-z3-" + Guid.NewGuid().ToString("N") + ".sh");
        var script = $$"""
            #!/bin/sh
            crash=0
            while IFS= read -r line; do
              case "$line" in
                *"{{crashOn}}"*) crash=1;;
                *"smt.bv.solver 0"*) crash=0;;
                "(check-sat"*) if [ "$crash" = 1 ]; then kill -SEGV $$; fi; echo unknown;;
                "(get-info :reason-unknown)") echo '(:reason-unknown "canceled")';;
                "(get-info :all-statistics)") echo '(:rlimit-count 1)';;
                "(echo "*) l="${line#(echo \"}"; echo "${l%\")}";;
              esac
            done
            """;
        File.WriteAllText(path, script.Replace("\r\n", "\n", StringComparison.Ordinal));
        return path;
    }

    [Fact]
    public void CrashInTheIntBlastingRetry_KeepsTheOtherStrategies_AndStaysUndecided()
    {
        if (OperatingSystem.IsWindows()) return;

        var result = Z3SolverRunner.RunUncached(FakeZ3("smt.bv.solver 2"), MixedScript, timeoutMs: 30_000);

        Assert.Equal(SmtStatus.Unknown, result.Status);
        Assert.Equal(ObligationVerdict.Undecided, ProofKernel.Decide(result.Status));
        Assert.DoesNotContain("Z3 crashed", result.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void CrashOnEveryStrategy_IsUndecidedAndSaysZ3Crashed()
    {
        if (OperatingSystem.IsWindows()) return;

        var result = Z3SolverRunner.RunUncached(FakeZ3("(set-option :rlimit"), MixedScript, timeoutMs: 30_000);

        Assert.Equal(SmtStatus.Unknown, result.Status);
        Assert.Equal(ObligationVerdict.Undecided, ProofKernel.Decide(result.Status));
        Assert.StartsWith("Z3 crashed", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("exit code 139", result.ErrorMessage, StringComparison.Ordinal);
    }
}
