using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

public sealed class SolverDeterminismAndCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "verifiable-rlimit-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void Rlimit_DoesNotLeakAcrossResetOnPooledWorker_AndCapturesReasonUnknown()
    {
        var z3 = Z3SolverRunner.DiscoverZ3Path();
        Assert.NotNull(z3);

        const string hardFloatScript = """
            (declare-const x (_ FloatingPoint 11 53))
            (declare-const y (_ FloatingPoint 11 53))
            (assert (= (fp.mul RNE x y) ((_ to_fp 11 53) RNE 3.0)))
            (assert (= (fp.add RNE x y) ((_ to_fp 11 53) RNE 5.0)))
            """;

        var constrained = Z3SolverRunner.RunUncached(z3!, hardFloatScript, timeoutMs: 30_000);
        // Run with an explicit tiny rlimit via Execute on a unique script so it hits the worker pool directly.
        var uniqueTag = Guid.NewGuid().ToString("N");
        var bounded = Z3SolverRunner.Execute(
            $"; {uniqueTag}\n" + hardFloatScript,
            rlimit: 50);

        Assert.Equal(SmtStatus.Unknown, bounded.Status);
        Assert.Equal("max. resource limit exceeded", bounded.ReasonUnknown);
        Assert.True(bounded.RlimitCount >= 50, $"Expected rlimit-count >= 50, got {bounded.RlimitCount}.");
        Assert.Contains("resource steps", bounded.ErrorMessage ?? string.Empty);
        Assert.Contains("max. resource limit exceeded", bounded.ErrorMessage ?? string.Empty);

        // Next query on the same worker pool without the tiny rlimit must NOT inherit :rlimit 50 across (reset).
        var followUp = Z3SolverRunner.Execute(
            $"; follow-{uniqueTag}\n(declare-const a Int)\n(assert (and (> a 0) (< a 0)))");
        Assert.Equal(SmtStatus.Unsat, followUp.Status);
        _ = constrained;
    }

    [Fact]
    public async Task LowVerifiableZ3Rlimit_EmitsVer103WithReasonAndStepCount()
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

        var props = new Dictionary<string, string>
        {
            ["build_property.VerifiableZ3Rlimit"] = "25"
        };
        var diags = await AnalyzerTestHarness.AnalyzeWithOptionsAsync(
            source,
            props,
            new VerifiableGatekeeperAnalyzer(),
            new VerifiableSmtAnalyzer());

        var ver103 = Assert.Single(diags.Where(d => d.Id == "VER103"));
        var msg = ver103.GetMessage();
        Assert.Contains("resource steps", msg);
        Assert.Contains("max. resource limit exceeded", msg);
    }

    [Fact]
    public void PortableSignedAnswerCache_SharesSignedEntriesAcrossDirectories_AndRejectsWrongOrShortSecrets()
    {
        var dirA = Path.Combine(_dir, "ci-runner-a");
        var dirB = Path.Combine(_dir, "ci-runner-b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        const string secret = "ci-hmac-secret-at-least-16-chars";
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        Assert.Null(SignedAnswerCache.OpenPortable(dirA, "short-secret"));

        var writer = SignedAnswerCache.OpenPortable(dirA, secret);
        Assert.NotNull(writer);
        writer!.Save(hash, new SmtQueryResult(SmtStatus.Unsat, hash, new Dictionary<string, string>(), null));

        // Copy only the .cache entry (no host-local cache.key file) to simulate restoring a CI cache on a fresh VM.
        var entryA = writer.EntryPath(hash)!;
        File.Copy(entryA, Path.Combine(dirB, Path.GetFileName(entryA)));

        var readerGood = SignedAnswerCache.OpenPortable(dirB, secret);
        Assert.NotNull(readerGood);
        Assert.True(readerGood!.TryLoad(hash, out var loaded));
        Assert.Equal(SmtStatus.Unsat, loaded!.Status);

        var readerWrong = SignedAnswerCache.OpenPortable(dirB, "different-ci-hmac-secret-value!!");
        Assert.NotNull(readerWrong);
        Assert.False(readerWrong!.TryLoad(hash, out _));
    }

    [Fact]
    public void Z3ContentIdentity_IsPathAndTimestampIndependent_AndChangesWhenBytesChange()
    {
        var dir1 = Path.Combine(_dir, "vm1");
        var dir2 = Path.Combine(_dir, "vm2");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);

        var z3A = Path.Combine(dir1, "z3");
        var z3B = Path.Combine(dir2, "z3");
        File.WriteAllText(z3A, "pinned-z3-binary-bytes-v1");
        File.WriteAllText(z3B, "pinned-z3-binary-bytes-v1");
        File.SetLastWriteTimeUtc(z3A, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(z3B, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        var idA = Z3SolverRunner.Z3ContentIdentity(z3A);
        var idB = Z3SolverRunner.Z3ContentIdentity(z3B);
        Assert.Equal(idA, idB);

        File.WriteAllText(z3B, "pinned-z3-binary-bytes-v2-modified");
        var idBChanged = Z3SolverRunner.Z3ContentIdentity(z3B);
        Assert.NotEqual(idA, idBChanged);
    }
}
