using System;
using System.Collections.Generic;
using System.Linq;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The text around a Z3 call: the cache key, and reading Z3's answers back.
/// </summary>
public class SolverPlumbingTests
{
    /// <summary>A decimal is a Real in the model; Z3 prints a whole Real as <c>999999.0</c>, which must still read as a decimal literal.</summary>
    [Theory]
    [InlineData("999999.0", "999999.0m")]
    [InlineData("(- 2.0)", "-2.0m")]
    [InlineData("(/ 1999999.0 2.0)", "999999.5m")]
    [InlineData("(/ (- 1.0) 2.0)", "-0.5m")]
    [InlineData("(mk-Dt_Ledger_1 (/ 1999999.0 2.0) 999999.0)", "Ledger_1(999999.5m, 999999.0m)")]
    [InlineData("7", "7")]
    public void FormatSmtValue_WritesEveryRealAsADecimalLiteral(string raw, string expected)
        => Assert.Equal(expected, Z3SolverRunner.FormatSmtValue(raw));

    private const string Solver = "/opt/z3|/opt/z3|123|456";

    public static TheoryData<string, string, int, string, (string, string)[], string, string, int, string, (string, string)[]> KeysTheOldFormatConfused => new()
    {
        // The script itself ends with what the eval list used to look like.
        { Solver, "", 2500, "(check-sat)\nEVALS:\nk=e", [], Solver, "", 2500, "(check-sat)", [("k", "e")] },
        // '=' inside a key or an expression moved the split point.
        { Solver, "", 2500, "s", [("a=b", "c")], Solver, "", 2500, "s", [("a", "b=c")] },
        // A newline inside an expression read as the start of another entry.
        { Solver, "", 2500, "s", [("a", "b\nc=d")], Solver, "", 2500, "s", [("a", "b"), ("c", "d")] },
        // An empty mode was left out, so a solver identity ending in a mode name stood in for it.
        { Solver + "\nCORE", "", 2500, "s", [], Solver, "CORE", 2500, "s", [] },
        // Fields could shift: here the timeout of one key lines up with the script of the other.
        { Solver + "\n2500", "", 1, "s", [], Solver, "", 2500, "1\ns", [] },
    };

    [Theory]
    [MemberData(nameof(KeysTheOldFormatConfused))]
    public void CacheKey_DiffersForDifferentQueries(
        string solverA, string modeA, int timeoutA, string scriptA, (string, string)[] evalsA,
        string solverB, string modeB, int timeoutB, string scriptB, (string, string)[] evalsB)
    {
        var a = Z3SolverRunner.BuildHashInput(solverA, modeA, timeoutA, scriptA, evalsA);
        var b = Z3SolverRunner.BuildHashInput(solverB, modeB, timeoutB, scriptB, evalsB);

        Assert.NotEqual(a, b);
        Assert.NotEqual(Z3SolverRunner.ComputeSha256(a), Z3SolverRunner.ComputeSha256(b));
    }

    [Fact]
    public void CacheKey_NoEvalsAndAnEmptyEvalListAreTheSameQuery()
    {
        Assert.Equal(
            Z3SolverRunner.BuildHashInput(Solver, "", 2500, "s", null),
            Z3SolverRunner.BuildHashInput(Solver, "", 2500, "s", Array.Empty<(string, string)>()));
    }

    [Fact]
    public void Sha256_HashesUnpairedSurrogatesExactly()
    {
        // UTF-8 encoding turns both into U+FFFD, so they used to hash alike. Length headers in the key can
        // themselves be unpaired surrogates (a field of 55296 characters starts with U+0000 U+D800).
        Assert.NotEqual(Z3SolverRunner.ComputeSha256("\ud800"), Z3SolverRunner.ComputeSha256("\udbff"));
        Assert.NotEqual(Z3SolverRunner.ComputeSha256("a\ud800b"), Z3SolverRunner.ComputeSha256("a\ufffdb"));
    }

    [Fact]
    public void ParseModel_BackslashBeforeTheClosingQuoteEndsTheString()
    {
        // SMT-LIB 2.6 escapes a quote as "" and has no backslash escape, so "C:\" is a complete literal.
        const string model = "(\n  (define-fun p_s () VerStr\n    (str-val \"C:\\\"))\n  (define-fun p_t () VerStr\n    (str-val \"a\"\"b\"))\n  (define-fun p_n () Int\n    7)\n)\n";

        var parsed = Z3SolverRunner.ParseModel(model);

        Assert.Equal("\"C:\\\"", parsed["p_s"]);
        Assert.Equal("\"a\"\"b\"", parsed["p_t"]);
        Assert.Equal("7", parsed["p_n"]);
    }

    [Fact]
    public void ModelValueSpellingASentinel_DoesNotEndTheReadEarly()
    {
        // Z3 breaks the interpretation of `f` over several lines, and one of them is exactly the quoted text
        // "__VERIFIABLE_MODEL_DONE__". That line used to end the model read: `k` was lost, and the rest of the
        // model stayed in the pipe to be read as the answer to the next command.
        var longArg = new string('a', 80);
        var script =
            $"; {Guid.NewGuid():N}\n" +
            "(declare-const k Int)\n" +
            "(declare-fun f (String) String)\n" +
            $"(assert (= (f \"{longArg}\") \"__VERIFIABLE_MODEL_DONE__\"))\n" +
            "(assert (= (f \"b\") \"__VERIFIABLE_EVAL_DONE__\"))\n" +
            "(assert (= k 42))\n";
        var evals = new List<(string Key, string SmtExpr)> { ("k_eval", "k"), ("f_b", "(f \"b\")") };

        var first = Z3SolverRunner.Execute(script, satEvalExprs: evals);

        Assert.Equal(SmtStatus.Sat, first.Status);
        Assert.Equal("42", first.Model["k"]);
        Assert.Equal("42", first.Model["k_eval"]);
        Assert.Equal("\"__VERIFIABLE_EVAL_DONE__\"", first.Model["f_b"]);

        // The same worker must still be in step: each later answer is its own.
        for (var i = 0; i < 6; i++)
        {
            var unsat = Z3SolverRunner.Execute($"; {Guid.NewGuid():N}\n(declare-const x Int)\n(assert (> x {i}))\n(assert (< x {i}))\n");
            Assert.Equal(SmtStatus.Unsat, unsat.Status);

            var sat = Z3SolverRunner.Execute($"; {Guid.NewGuid():N}\n(declare-const y Int)\n(assert (= y {i + 100}))\n");
            Assert.Equal(SmtStatus.Sat, sat.Status);
            Assert.Equal((i + 100).ToString(System.Globalization.CultureInfo.InvariantCulture), sat.Model["y"]);
        }
    }

    // An index i below n as bit-vectors, n the bit-vector of an Int count c: so (bv2int i) < c. Z3's default bit-vector solver
    // answers unknown; its int-blasting solver decides it (#184).
    private const string MixedSortsScript = """
        (declare-const c Int)
        (declare-const i (_ BitVec 32))
        (declare-const n (_ BitVec 32))
        (assert (and (<= 0 c) (<= c 2147483647)))
        (assert (= c (bv2int n)))
        (assert (and (bvsge i (_ bv0 32)) (bvslt i n)))
        (assert (not (< (bv2int i) c)))
        """;

    [Fact]
    public void AQueryThatMixesIntsAndBitVectors_IsDecidedByTheIntBlastingRetry_AndTheNextQueryIsUnaffected()
    {
        Assert.True(Z3SolverRunner.MixesIntsAndBitVectors(MixedSortsScript));
        Assert.False(Z3SolverRunner.MixesIntsAndBitVectors(UnsatScript));

        var mixed = Z3SolverRunner.Execute($"; {Guid.NewGuid():N}\n" + MixedSortsScript);
        Assert.Equal(SmtStatus.Unsat, mixed.Status);

        var sat = Z3SolverRunner.Execute($"; {Guid.NewGuid():N}\n(declare-const v (_ BitVec 32))\n(assert (= (bvmul v (_ bv3 32)) (_ bv21 32)))\n");
        Assert.Equal(SmtStatus.Sat, sat.Status);
        Assert.Equal("7", sat.Model["v"]);
    }

    // A double product that cannot pass 2^63, beside an unrelated Int. The Int keeps Z3 off its floating-point tactic, and
    // plain (check-sat) and the preprocessing retry both run out of budget; the floating-point retry decides it (#311).
    private const string MixedFloatScript = """
        (declare-const n Int)
        (declare-const x Float64)
        (declare-const y Float64)
        (define-fun L () Float64 (fp #b0 #b10000111110 #b0000000000000000000000000000000000000000000000000000))
        (assert (and (<= 0 n) (<= n 100)))
        (assert (fp.leq (fp.abs x) L))
        (assert (fp.leq (fp.abs y) ((_ to_fp 11 53) RNE 1.0)))
        (assert (not (fp.leq (fp.abs (fp.mul RNE x y)) L)))
        """;

    [Fact]
    public void AQueryThatMixesFloatsAndInts_IsDecidedByTheFloatingPointRetry()
    {
        Assert.True(Z3SolverRunner.UsesFloatingPoint(MixedFloatScript));
        Assert.False(Z3SolverRunner.UsesFloatingPoint(UnsatScript));
        Assert.False(Z3SolverRunner.UsesFloatingPoint(MixedSortsScript));

        var mixed = Z3SolverRunner.Execute($"; {Guid.NewGuid():N}\n" + MixedFloatScript);
        Assert.Equal(SmtStatus.Unsat, mixed.Status);
    }

    private const string UnsatScript = "(declare-const x Int)\n(assert (> x 5))\n(assert (< x 3))";

    /// <summary>A stand-in solver that goes silent on its first <paramref name="silentStarts"/> starts, then runs the real one.</summary>
    private static string FakeSolver(string dir, int silentStarts, string counterFile)
    {
        var real = Z3SolverRunner.DiscoverZ3Path();
        Assert.NotNull(real);
        var path = System.IO.Path.Combine(dir, "fake-z3.sh");
        System.IO.File.WriteAllText(path, $"""
            #!/bin/sh
            echo x >> "{counterFile}"
            if [ "$(wc -l < "{counterFile}")" -le {silentStarts} ]; then exec sleep 600; fi
            exec "{real}" "$@"
            """.Replace("\r\n", "\n"));
        return path;
    }

    [Fact]
    public void AStalledWorker_IsRetriedOnceOnAFreshWorker()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in solver is a shell script; the retry logic is the same everywhere

        var dir = System.IO.Directory.CreateTempSubdirectory("verifiable-stall-").FullName;
        try
        {
            var counter = System.IO.Path.Combine(dir, "starts.txt");
            var fake = FakeSolver(dir, silentStarts: 1, counter);

            // Long enough for a fresh Z3 to start and answer on a loaded CI runner; the stalled first worker costs this
            // much waiting, so keep it to a few seconds.
            Z3SolverRunner.HardWaitExtraMsOverride = 4000;
            try
            {
                var result = Z3SolverRunner.RunUncached(fake, UnsatScript, timeoutMs: 200);

                Assert.Equal(SmtStatus.Unsat, result.Status);
                Assert.Equal(2, System.IO.File.ReadAllLines(counter).Length);
            }
            finally
            {
                Z3SolverRunner.HardWaitExtraMsOverride = null;
            }
        }
        finally
        {
            System.IO.Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AWorkerThatStallsTwice_GivesUp_AsUnknownNotAsAProof()
    {
        if (OperatingSystem.IsWindows()) return;

        var dir = System.IO.Directory.CreateTempSubdirectory("verifiable-stall-").FullName;
        try
        {
            var counter = System.IO.Path.Combine(dir, "starts.txt");
            var fake = FakeSolver(dir, silentStarts: 100, counter);

            Z3SolverRunner.HardWaitExtraMsOverride = 300;
            try
            {
                var result = Z3SolverRunner.RunUncached(fake, UnsatScript, timeoutMs: 200);

                Assert.Equal(SmtStatus.Unknown, result.Status);
                Assert.Equal(2, System.IO.File.ReadAllLines(counter).Length);
            }
            finally
            {
                Z3SolverRunner.HardWaitExtraMsOverride = null;
            }
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch (System.IO.IOException) { /* a sleeping stand-in may still hold the folder */ }
        }
    }

    [Fact]
    public void AWorkerThatStallsOnTheEvalValues_IsRetried_NotAnsweredWithoutThem()
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in solver is a shell script; the retry logic is the same everywhere

        var dir = System.IO.Directory.CreateTempSubdirectory("verifiable-stall-").FullName;
        try
        {
            var counter = System.IO.Path.Combine(dir, "starts.txt");
            var real = Z3SolverRunner.DiscoverZ3Path();
            Assert.NotNull(real);

            // First start: answers sat and a model, then goes silent when asked for the eval values.
            var fake = System.IO.Path.Combine(dir, "fake-z3.sh");
            System.IO.File.WriteAllText(fake, $$"""
                #!/bin/bash
                echo x >> "{{counter}}"
                if [ "$(wc -l < "{{counter}}")" -gt 1 ]; then exec "{{real}}" "$@"; fi
                while IFS= read -r line; do
                  case "$line" in
                    *'(get-value'*) exec sleep 600 ;;
                    '(check-sat)') echo sat ;;
                    '(get-model)') echo '((define-fun k () Int 42))' ;;
                    '(echo "'*) s="${line#(echo \"}"; echo "${s%\")}" ;;
                  esac
                done
                """.Replace("\r\n", "\n"));

            const string script = "(declare-const k Int)\n(assert (= k 42))";
            var evals = new List<(string Key, string SmtExpr)> { ("k_eval", "k") };

            Z3SolverRunner.HardWaitExtraMsOverride = 4000;
            try
            {
                var result = Z3SolverRunner.RunUncached(fake, script, timeoutMs: 200, satEvalExprs: evals);

                Assert.Equal(SmtStatus.Sat, result.Status);
                Assert.Equal("42", result.Model["k_eval"]);
                Assert.Equal(2, System.IO.File.ReadAllLines(counter).Length);
            }
            finally
            {
                Z3SolverRunner.HardWaitExtraMsOverride = null;
            }
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch (System.IO.IOException) { /* a sleeping stand-in may still hold the folder */ }
        }
    }

    [Theory]
    [InlineData("unknown", "unsat", "Unsat")]
    [InlineData("unknown", "sat", "Sat")]
    [InlineData("unknown", "unknown", "Unknown")]
    [InlineData("sat", "unsat", "Sat")]
    [InlineData("unsat", "sat", "Unsat")]
    public void AnUndecidedQuery_GetsOneRetryWithAPreprocessingTactic_ADecidedOneDoesNot(string plain, string retry, string expected)
    {
        if (OperatingSystem.IsWindows()) return; // the stand-in solver is a shell script

        var dir = System.IO.Directory.CreateTempSubdirectory("verifiable-retry-").FullName;
        try
        {
            var fake = System.IO.Path.Combine(dir, "fake-z3.sh");
            System.IO.File.WriteAllText(fake, $$"""
                #!/bin/bash
                while IFS= read -r line; do
                  case "$line" in
                    '(check-sat-using'*) echo {{retry}} ;;
                    '(check-sat)') echo {{plain}} ;;
                    '(get-model)') echo '()' ;;
                    '(echo "'*) s="${line#(echo \"}"; echo "${s%\")}" ;;
                  esac
                done
                """.Replace("\r\n", "\n"));

            var result = Z3SolverRunner.RunUncached(fake, "(declare-const k Int)", timeoutMs: 2500);

            Assert.Equal(expected, result.Status.ToString());
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, recursive: true); } catch (System.IO.IOException) { }
        }
    }

    [Fact]
    public void AQueryPlainCheckSatCannotDecide_IsDecidedByTheRetry_WithARealSolver()
    {
        var z3 = Z3SolverRunner.DiscoverZ3Path();
        Assert.NotNull(z3);

        // Issue #160: Z3's default strategy gives up on this one within 2.5 s; simplify + solve-eqs + smt finds the model in ~0.1 s.
        const string script = """
            (declare-datatype VerStr ((str-null) (str-val (str-text String))))
            (declare-const p_x Int)
            (declare-const p_y Int)
            (declare-const p_b Bool)
            (declare-const bv_1_link (_ BitVec 32))
            (assert (and (>= p_x (- 2147483648)) (<= p_x 2147483647)))
            (assert (and (>= p_y (- 2147483648)) (<= p_y 2147483647)))
            (assert (and (and (= p_x 0) (= p_y 0)) p_b))
            (assert (=> (and (<= (- 2147483648) (ite (not (= (>= p_x 0) (>= p_x 0))) (- (div (abs p_x) (abs p_x))) (div (abs p_x) (abs p_x)))) (<= (ite (not (= (>= p_x 0) (>= p_x 0))) (- (div (abs p_x) (abs p_x))) (div (abs p_x) (abs p_x))) 2147483647)) (= (ite (not (= (>= p_x 0) (>= p_x 0))) (- (div (abs p_x) (abs p_x))) (div (abs p_x) (abs p_x))) (let ((_bw (bv2int bv_1_link))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)))))
            (assert (not (not (= (ite (and (<= (- 128) (ite (and (<= (- 2147483648) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y)) (<= (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) 2147483647)) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (+ (mod (- (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (- 2147483648)) 4294967296) (- 2147483648)))) (<= (ite (and (<= (- 2147483648) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y)) (<= (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) 2147483647)) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (+ (mod (- (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (- 2147483648)) 4294967296) (- 2147483648))) 127)) (ite (and (<= (- 2147483648) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y)) (<= (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) 2147483647)) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (+ (mod (- (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (- 2147483648)) 4294967296) (- 2147483648))) (+ (mod (- (ite (and (<= (- 2147483648) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y)) (<= (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) 2147483647)) (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (+ (mod (- (- (let ((_bw (bv2int (bvxor (_ bv4294967295 32) bv_1_link)))) (ite (>= _bw 2147483648) (- _bw 4294967296) _bw)) p_y) (- 2147483648)) 4294967296) (- 2147483648))) (- 128)) 256) (- 128))) 0))))
            """;

        var result = Z3SolverRunner.RunUncached(z3!, script, timeoutMs: 2500);

        Assert.Equal(SmtStatus.Sat, result.Status);
    }
}
