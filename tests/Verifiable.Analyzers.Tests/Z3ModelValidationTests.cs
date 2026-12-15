using System;
using System.IO;
using System.Linq;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #326. Z3 5.3.3 can answer <c>sat</c> wrongly on a query that turns an Int into a double through Reals. Z3 is asked to
/// check each model it finds, and an answer it flags is never acted on: a wrong <c>sat</c> on a premise or vacuity check
/// would say that contradictory assumptions can hold.
/// </summary>
public sealed class Z3ModelValidationTests
{
    // The query in #326. It is unsat: both sides are the same double.
    private const string WrongSatScript = """
        (declare-const i Int)
        (assert (<= 0 i 1000))
        (assert (not (fp.eq ((_ to_fp 11 53) RNE (to_real i)) ((_ to_fp 11 53) RNE ((_ int2bv 64) i)))))
        """;

    private static string Z3() => Z3SolverRunner.DiscoverZ3Path() ?? throw new InvalidOperationException("Z3 not found.");

    [Fact]
    public void AnUnsatQueryZ3MayAnswerSatWrongly_IsNeverSat()
    {
        var result = Z3SolverRunner.RunUncached(Z3(), WrongSatScript, timeoutMs: 30_000);

        // Unsat is the true answer (another strategy may find it); undecided is acceptable; sat never is.
        Assert.NotEqual(SmtStatus.Sat, result.Status);
        Assert.NotEqual(SmtStatus.Error, result.Status);
    }

    [Fact]
    public void ACorrectSat_StillComesWithItsModel()
    {
        var result = Z3SolverRunner.RunUncached(Z3(), "(declare-const a Int)\n(assert (= a 7))", timeoutMs: 30_000);

        Assert.Equal(SmtStatus.Sat, result.Status);
        Assert.Equal("7", result.Model["a"]);
    }

    [Fact]
    public void OnlyValuesWiderThanSixtyFourBits_BecomeFloatsThroughReals()
    {
        // The pattern Z3 gets wrong. A 64-bit value goes through its bit-vector; only a wider one (Int128 and the like,
        // where a 128-bit vector is far slower) still goes through Reals, and its answers are checked like any other.
        var dir = Path.Combine(FindRepoRoot(), "src", "Verifiable.Analyzers");
        var uses = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(p => File.ReadLines(p)
                .Where(l => l.Contains("Rne} (to_real", StringComparison.Ordinal))
                .Select(_ => Path.GetFileName(p)))
            .Order(StringComparer.Ordinal);

        Assert.Equal("CfgSsaLowerer.WideIntegers.cs, ContractExpressionTranslator.cs", string.Join(", ", uses));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Verifiable.NET.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void AnswersCachedBeforeModelsWereChecked_AreNotReadBack()
    {
        var key = Z3SolverRunner.BuildHashInput("z3", string.Empty, 30_000, "(check-sat)", satEvalExprs: null);

        Assert.Contains("model_validate", key, StringComparison.Ordinal);
    }
}
