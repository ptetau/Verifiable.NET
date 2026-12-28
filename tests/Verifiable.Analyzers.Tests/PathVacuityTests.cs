using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// A callee guarantee that cannot hold where it is called makes every later goal on that path "proved".
/// VER105 reports it at the call. Dead code and unreachable calls stay quiet. When Z3 cannot decide a
/// premise check, VER106 says the proofs may be vacuous instead of staying silent.
/// </summary>
public class PathVacuityTests
{
    private const string Axioms = """
        using Verifiable.Contracts;

        public static class Ax
        {
            [PureAxiom]
            public static int Weird(int x)
            {
                Spec.Ensures<int>(r => r > x && r < x, "Impossible guarantee.");
                return x;
            }

            [PureAxiom]
            public static int Abs(int x)
            {
                Spec.Ensures<int>(r => r >= 0 && (r == x || r == -x), "Absolute values are never negative.");
                return x < 0 ? -x : x;
            }

            [PureAxiom]
            public static int Split(int x)
            {
                Spec.Ensures<int>(r => r > x, "Grows.");
                Spec.Ensures<int>(r => r < x, "Shrinks.");
                return x;
            }

            [PureAxiom]
            public static int WeirdWhenPositive(int x)
            {
                Spec.EnsuresWhen<int>(x > 0, r => r > x && r < x, "Impossible for positive inputs.");
                return x;
            }

            [PureAxiom]
            public static int Root(int x)
            {
                Spec.Requires(x >= 0, "Roots are taken of non-negative numbers.");
                Spec.Ensures<int>(r => r >= 0 && x >= 0, "Roots are non-negative.");
                return x;
            }

            [PureAxiom]
            public static int Hard(int x, int y, int z)
            {
                Spec.Ensures<int>(r => r == x && x * x * x + y * y * y + z * z * z == 42 && x > 1000, "A sum of cubes Z3 cannot settle quickly.");
                return x;
            }
        }

        """;

    private static async Task<Diagnostic[]> AnalyzeAsync(string source) =>
        (await AnalyzerTestHarness.AnalyzeAsync(Axioms + source, new VerifiableSmtAnalyzer()))
            .Where(d => d.Id.StartsWith("VER", System.StringComparison.Ordinal))
            .ToArray();

    private static int LineOf(Diagnostic d) => d.Location.GetLineSpan().StartLinePosition.Line;

    private static int LineContaining(string source, string text) =>
        (Axioms + source).Split('\n').Select((l, i) => (l, i)).Single(x => x.l.Contains(text)).i;

    [Fact]
    public async Task ImpossibleGuarantee_OnOneBranch_IsRejectedAtTheCall()
    {
        const string source = """
            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Ensures<int>(r => r == 42, "Nonsense that only an impossible guarantee could prove.");
                    if (a > 0) return Ax.Weird(a);
                    return 42;
                }
            }
            """;
        var diags = await AnalyzeAsync(source);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(DiagnosticSeverity.Error, vacuous.Severity);
        Assert.Equal(LineContaining(source, "return Ax.Weird(a)"), LineOf(vacuous));
        var message = vacuous.GetMessage();
        Assert.Contains("Ax.Weird: Spec.Ensures<int>(r => r > x && r < x", message);
        Assert.Contains("Calc.M", message);
        Assert.Contains("Impossible guarantee.", message);
        Assert.DoesNotContain(diags, d => d.Id is "VER102" or "VER106");
    }

    [Fact]
    public async Task DefensiveDeadCode_AfterAGuarantee_IsNotReported()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class Calc
            {
                public static int M(int x)
                {
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    if (x != 0)
                    {
                        var r = Ax.Abs(x);
                        if (r < 0) return -1; // dead, because Abs never returns a negative number
                        return r;
                    }
                    return 0;
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER102" or "VER106");
    }

    [Fact]
    public async Task UnreachableCall_IsNotReported()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Requires(a > 0, "Only positive inputs.");
                    Spec.Ensures<int>(r => r == 42, "Always 42.");
                    if (a < 0) return Ax.Weird(a); // dead code: the call is never reached
                    return 42;
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER102" or "VER106");
    }

    [Fact]
    public async Task GuaranteesThatClashWithEachOther_AreRejected_AndTheClashIsNamed()
    {
        const string source = """
            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Ensures<int>(r => r == 42, "Nonsense.");
                    if (a > 0) return Ax.Split(a);
                    return 42;
                }
            }
            """;
        var diags = await AnalyzeAsync(source);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(LineContaining(source, "return Ax.Split(a)"), LineOf(vacuous));
        var message = vacuous.GetMessage();
        Assert.Contains("Guarantee Ax.Split: Spec.Ensures<int>(r => r < x", message);
        Assert.Contains("CalleeEnsures: Ax.Split: Spec.Ensures<int>(r => r > x", message);
    }

    [Fact]
    public async Task GuardedGuarantee_ImpossibleUnderItsGuard_IsRejected()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Ensures<int>(r => r == 42 || a <= 0, "Nonsense for positive inputs.");
                    return Ax.WeirdWhenPositive(a);
                }
            }
            """);

        Assert.Contains(diags, d => d.Id == "VER105" && d.GetMessage().Contains("Ax.WeirdWhenPositive"));
    }

    [Fact]
    public async Task BrokenCalleePrecondition_IsReportedOnce_NotAsVacuity()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Ensures<int>(r => r >= 0, "Never negative.");
                    if (a < 0) return Ax.Root(a); // the precondition fails; its guarantee does not apply here
                    return a;
                }
            }
            """);

        Assert.Contains(diags, d => d.Id == "VER102");
        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER106");
    }

    [Fact]
    public async Task ClashWithAnEarlierCallOnTheBranch_IsRejectedAtTheLaterCall()
    {
        const string source = """
            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Ensures<int>(r => r == 42, "Nonsense.");
                    if (a > 0)
                    {
                        var b = Ax.Abs(a);
                        return Ax.Weird(b) + 0;
                    }
                    return 42;
                }
            }
            """;
        var diags = await AnalyzeAsync(source);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(LineContaining(source, "return Ax.Weird(b)"), LineOf(vacuous));
        Assert.Contains("Ax.Weird", vacuous.GetMessage());
    }

    [Fact]
    public async Task ImpossibleReturnTypeOfACall_OnOneBranch_IsRejected()
    {
        // Type rules of call results are assumed on every path, so the whole-method check catches them.
        var diags = await AnalyzeAsync("""
            [TypeAlias<int>("Impossible on purpose.")]
            public readonly partial record struct Never
            {
                public static bool IsValid(int value) => value > 0 && value < 0;
            }

            public static class Src
            {
                [PureAxiom]
                public static Never Make(int x) => default;
            }

            [Verifiable]
            public static class Calc
            {
                public static int M(int a)
                {
                    Spec.Ensures<int>(r => r == 42, "Nonsense.");
                    if (a > 0) return Src.Make(a).Value;
                    return 42;
                }
            }
            """);

        Assert.Contains(diags, d => d.Id == "VER105" && d.GetMessage().Contains("Calc.M"));
        Assert.DoesNotContain(diags, d => d.Id == "VER102");
    }

    [Fact]
    public async Task UndecidedWholeMethodCheck_StopsTheBuild()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class Cubes
            {
                public static long M(long x, long y, long z)
                {
                    Spec.Requires(x > 1000 && x < 1000000 && y > -1000000 && y < 1000000 && z > -1000000 && z < 1000000 && x * x * x + y * y * y + z * z * z == 42, "A sum of cubes Z3 cannot settle quickly.");
                    Spec.Ensures<long>(r => r == x, "Returns x.");
                    return x;
                }
            }
            """);

        var undecided = Assert.Single(diags, d => d.Id == "VER106");
        Assert.Equal(DiagnosticSeverity.Error, undecided.Severity);
        Assert.Contains("Cubes.M", undecided.GetMessage());
        Assert.Contains("may be vacuous", undecided.GetMessage());
        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER102");
        // The premise's cubes also carry overflow checks. They are non-linear, so on a slow runner Z3 may not settle
        // them in time and correctly reports VER103 for them; that is not what this test is about. Any other VER103
        // (for the premise check itself, or the postcondition) would be.
        Assert.DoesNotContain(diags, d => d.Id == "VER103" && !d.GetMessage().Contains("overflow check", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UndecidedGuaranteeCheck_StopsTheBuild()
    {
        var diags = await AnalyzeAsync("""
            [Verifiable]
            public static class Cubes
            {
                public static int M(int x, int y, int z)
                {
                    Spec.Ensures<int>(r => r >= x || x <= 0, "Never below x.");
                    if (x > 0) return Ax.Hard(x, y, z);
                    return x;
                }
            }
            """);

        // Which check Z3 gives up on first depends on its search order, which differs between platforms: the check on
        // the callee guarantee at the call, or the earlier check that all assumptions can hold at once (the
        // int-range facts on x, y and z make the cubes harder to settle). Either way it is one VER106 error.
        var undecided = Assert.Single(diags, d => d.Id == "VER106");
        Assert.Equal(DiagnosticSeverity.Error, undecided.Severity);
        var message = undecided.GetMessage();
        Assert.True(
            (message.Contains("at the call on line", StringComparison.Ordinal) && message.Contains("Ax.Hard", StringComparison.Ordinal)) ||
            message.Contains("whether the method's assumptions can all hold at once", StringComparison.Ordinal),
            "VER106 should name the undecided check, but said: " + message);
        Assert.DoesNotContain(diags, d => d.Id is "VER105" or "VER102" or "VER103");
    }

    /// <summary>
    /// A decimal compared later in the method adds a fact about every rounded result made before it: no rounding
    /// crosses a decimal (#205). The guarantee claims <c>4m / 3m == 1m</c>, which the facts known at the call allow (the
    /// quotient is only known to lie between 1 and 2); the later comparison with <c>1.2m</c> shows it cannot hold. The
    /// method's premises hold as a whole (on the other branch), so before #205 nothing was reported.
    /// </summary>
    [Fact]
    public async Task GuaranteeThatClashesOnlyWithALaterFact_OnItsPath_IsRejectedAtTheCall()
    {
        const string source = """
            public static class Dec
            {
                [PureAxiom]
                public static decimal Third(decimal x)
                {
                    Spec.Ensures<decimal>(r => x == 4m && r == x / 3m && r == 1m, "Wrong on purpose: 4m / 3m is not 1m.");
                    return 1m;
                }
            }

            [Verifiable]
            public static class Calc
            {
                public static int M(decimal x, int a)
                {
                    Spec.Ensures<int>(r => r == 42 || a <= 0, "Nonsense that only an impossible guarantee could prove.");
                    if (a > 0)
                    {
                        var t = Dec.Third(x);
                        if (t < 1.2m) return 41;
                        return 42;
                    }
                    return 0;
                }
            }
            """;
        var diags = await AnalyzeAsync(source);

        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(LineContaining(source, "var t = Dec.Third(x);"), LineOf(vacuous));
        Assert.Contains("Dec.Third", vacuous.GetMessage());
        Assert.DoesNotContain(diags, d => d.Id is "VER102" or "VER106");
    }

    /// <summary>
    /// Before #205 an undecided whole-method check skipped the per-call checks, so an impossible guarantee on one path
    /// was hidden behind the VER106 report. Both are reported now.
    /// </summary>
    [Fact]
    public async Task ImpossibleGuarantee_IsRejected_EvenWhenTheWholeMethodCheckIsUndecided()
    {
        const string source = """
            [Verifiable]
            public static class Cubes
            {
                public static int M(int x, int y, int z, int a)
                {
                    Spec.Ensures<int>(r => r == 42 || a <= 0, "Nonsense for positive inputs.");
                    if (a > 0) return Ax.Weird(a);
                    return Ax.Hard(x, y, z);
                }
            }
            """;
        var diags = await AnalyzeAsync(source);

        // Whether all assumptions can hold at once needs the sum of cubes on the other branch, which Z3 cannot settle.
        var undecided = Assert.Single(diags, d => d.Id == "VER106");
        Assert.Contains("Cubes.M", undecided.GetMessage());
        var vacuous = Assert.Single(diags, d => d.Id == "VER105");
        Assert.Equal(LineContaining(source, "if (a > 0) return Ax.Weird(a)"), LineOf(vacuous));
        Assert.Contains("Ax.Weird", vacuous.GetMessage());
        Assert.DoesNotContain(diags, d => d.Id == "VER102");
    }
}
