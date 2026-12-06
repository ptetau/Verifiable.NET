using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Proofs by induction (#203): <c>[Ghost]</c> lemmas called from verified code (proved where declared, with a
/// <c>Spec.Decreases</c> when they recurse; assumed at a call once its preconditions hold; removed from the compiled
/// code), and the laws of exact <c>Spec.Sum</c>s (the split of a range in two, and the step at the start of a range).
/// </summary>
public class InductiveProofTests
{
    private static async Task<List<Diagnostic>> AnalyzeAsync(string body, string attribute = "")
    {
        var source = $$"""
            using System.Collections.Immutable;
            using System.Diagnostics;
            using System.Linq;
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable] {{attribute}}
            public static class L
            {
                {{body}}
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "AD0001").ToList();
    }

    private static string Show(IEnumerable<Diagnostic> diags) => string.Join("\n", diags.Select(d => $"{d.Id}: {d.GetMessage()}"));

    private static void AssertProved(List<Diagnostic> errors) => Assert.True(errors.Count == 0, Show(errors));

    /// <summary>Refuted, or undecided: double sums of unknown terms can be too much for Z3 within the step budget.</summary>
    private static void AssertNotProved(List<Diagnostic> errors, string text) =>
        Assert.True(errors.Any(d => d.Id is "VER102" or "VER103" && d.GetMessage().Contains(text)), Show(errors));

    private static void AssertReported(List<Diagnostic> errors, string id, string text) =>
        Assert.True(errors.Any(d => d.Id == id && d.GetMessage().Contains(text)), Show(errors));

    private const string Triangle = """
        [Ghost, Conditional("VERIFIABLE_SPEC")]
        public static void Triangle(int n)
        {
            Spec.Requires(n >= 0 && n <= 10000);
            Spec.Decreases(n);
            Spec.Ensures(Spec.Sum(0, n, k => (long)k) == (long)n * (n - 1) / 2);
            if (n > 0) Triangle(n - 1);
        }
        """;

    private const string Bounded = """
        [Ghost, Conditional("VERIFIABLE_SPEC")]
        public static void Bounded(ImmutableArray<int> xs, int s, int e)
        {
            Spec.Requires(!xs.IsDefault && 0 <= s && s <= e && e <= xs.Length && xs.All(x => x >= 0 && x <= 100));
            Spec.Decreases(e - s);
            Spec.Ensures(Spec.Sum(s, e, i => (long)xs[i]) >= 0 && Spec.Sum(s, e, i => (long)xs[i]) <= 100L * (e - s));
            if (s < e) Bounded(xs, s, e - 1);
        }
        """;

    // ----- [Ghost] lemmas --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Lemma_IsProvedByInduction_AndAssumedWhereItIsCalled()
    {
        AssertProved(await AnalyzeAsync(Triangle + """
            public static long Closed(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k));
                Triangle(n);
                return (long)n * (n - 1) / 2;
            }
            """));
    }

    [Fact]
    public async Task WithoutTheLemmaCall_TheClosedFormIsNotProved()
    {
        var errors = await AnalyzeAsync(Triangle + """
            public static long Closed(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k));
                return (long)n * (n - 1) / 2;
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Closed");
    }

    [Fact]
    public async Task LemmaCalledInABranch_IsAssumedOnlyThere()
    {
        var errors = await AnalyzeAsync(Triangle + """
            public static long Closed(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k));
                if (n > 5) Triangle(n);
                return (long)n * (n - 1) / 2;
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Closed");
    }

    [Fact]
    public async Task LemmaWithAWrongPostcondition_IsRefutedWhereItIsDeclared()
    {
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Triangle(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Spec.Decreases(n);
                Spec.Ensures(Spec.Sum(0, n, k => (long)k) == (long)n * (n + 1) / 2);
                if (n > 0) Triangle(n - 1);
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Triangle");
    }

    [Fact]
    public async Task RecursiveLemmaWithoutAMeasure_IsRefused()
    {
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Down(int n)
            {
                Spec.Requires(n >= 0);
                Spec.Ensures(n >= 0);
                if (n > 0) Down(n - 1);
            }
            """);
        AssertReported(errors, "VER101", "has no `Spec.Decreases(...)`");
    }

    [Fact]
    public async Task LemmaThatProvesItselfByCallingItself_IsRefuted()
    {
        // Without the measure check this "proof" of anything would be accepted: the call assumes what it proves.
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Anything(int n)
            {
                Spec.Requires(n >= 0 && n <= 10);
                Spec.Decreases(n);
                Spec.Ensures(n == 0);
                Anything(n);
            }
            """);
        AssertReported(errors, "VER102", "RecursionDecreases of L.Anything");
    }

    [Fact]
    public async Task LemmaWhosePreconditionsCannotHold_IsVacuous()
    {
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Never(int n)
            {
                Spec.Requires(n > 0 && n < 0);
                Spec.Ensures(false);
            }
            """);
        AssertReported(errors, "VER105", "Premises of L.Never contradict each other");
    }

    [Fact]
    public async Task LemmaCall_MustMeetItsPreconditions()
    {
        var errors = await AnalyzeAsync(Triangle + """
            public static int Use(int n)
            {
                Spec.Requires(n >= -5 && n <= 5);
                Triangle(n);
                return n;
            }
            """);
        AssertReported(errors, "VER102", "on L.Triangle");
    }

    private const string Count = """
        [Ghost, Conditional("VERIFIABLE_SPEC")]
        public static void Count<T>(ImmutableArray<T> xs, int n)
        {
            Spec.Requires(!xs.IsDefault && n >= 0 && n <= xs.Length);
            Spec.Decreases(n);
            Spec.Ensures(Spec.Sum(0, n, i => 1L) == n);
            if (n > 0) Count(xs, n - 1);
        }
        """;

    [Fact]
    public async Task GenericLemma_IsProvedForEveryTypeArgument_AndAssumedAtEachCall()
    {
        // #228: proved once with T opaque (the recursive call's measure reads the callee's n, not the caller's), then
        // instantiated at each call.
        AssertProved(await AnalyzeAsync(Count + """
            public static long OfStrings(ImmutableArray<string> xs)
            {
                Spec.Requires(!xs.IsDefault);
                Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => 1L));
                Count(xs, xs.Length);
                return xs.Length;
            }
            public static long OfInts(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 2);
                Spec.Ensures<long>(r => r == Spec.Sum(0, 2, i => 1L));
                Count<int>(xs, 2);
                return 2;
            }
            """));
    }

    [Fact]
    public async Task GenericLemma_WithAWrongPostcondition_IsRefuted()
    {
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Count<T>(ImmutableArray<T> xs, int n)
            {
                Spec.Requires(!xs.IsDefault && n >= 0 && n <= xs.Length);
                Spec.Decreases(n);
                Spec.Ensures(Spec.Sum(0, n, i => 1L) == n + 1);
                if (n > 0) Count(xs, n - 1);
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Count");
    }

    [Fact]
    public async Task GenericLemma_ThatProvesItselfByCallingItself_IsRefuted()
    {
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Anything<T>(ImmutableArray<T> xs, int n)
            {
                Spec.Requires(!xs.IsDefault && n >= 0 && n <= 10);
                Spec.Decreases(n);
                Spec.Ensures(n == 0);
                Anything(xs, n);
            }
            """);
        AssertReported(errors, "VER102", "RecursionDecreases of L.Anything");
    }

    [Fact]
    public async Task GenericLemmaCall_MustMeetItsPreconditions()
    {
        var errors = await AnalyzeAsync(Count + """
            public static int Use(ImmutableArray<string> xs)
            {
                Spec.Requires(!xs.IsDefault);
                Count(xs, xs.Length + 1);
                return 0;
            }
            """);
        AssertReported(errors, "VER102", "on L.Count");
    }

    [Fact]
    public async Task GenericLemma_DoesNotKnowTheEqualityOfItsTypeParameter()
    {
        // Equals need not be reflexive for every T (an unsealed class can override it), so this is not proved for every T.
        var errors = await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            internal static void Refl<T>(T a) { Spec.Ensures(System.Collections.Generic.EqualityComparer<T>.Default.Equals(a, a)); }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Refl");
    }

    [Fact]
    public async Task GhostCallFromCode_WithoutConditional_IsRefused()
    {
        // Not removed from the compiled code, it would run proof-only code (here a deep recursion) at run time.
        var errors = await AnalyzeAsync("""
            [Ghost]
            public static void Down(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Spec.Decreases(n);
                Spec.Ensures(n >= 0);
                if (n > 0) Down(n - 1);
            }
            public static int Use(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Down(n);
                return n;
            }
            """);
        AssertReported(errors, "VER006", "`L.Down(...)` is a `[Ghost]` member");
    }

    [Fact]
    public async Task GhostFunctionCalledFromCode_IsStillRefused()
    {
        var errors = await AnalyzeAsync("""
            [Ghost]
            public static int Sq(int x)
            {
                Spec.Requires(x >= -1000 && x <= 1000);
                return x * x;
            }
            public static int Use(int x)
            {
                Spec.Requires(x >= -1000 && x <= 1000);
                return Sq(x);
            }
            """);
        AssertReported(errors, "VER006", "`L.Sq(...)` is a `[Ghost]` member");
    }

    [Fact]
    public async Task LemmaOutsideAVerifiableType_IsNotALemma()
    {
        // Nothing proved its postcondition, so a call may not assume it.
        var source = """
            using System.Diagnostics;
            using Verifiable.Contracts;
            namespace Sample;
            public static class Facts
            {
                [Ghost, Conditional("VERIFIABLE_SPEC")]
                public static void False(int n) { Spec.Ensures(n != n); }
            }
            [Verifiable]
            public static class L
            {
                public static int Use(int n)
                {
                    Spec.Ensures<int>(r => r == 1);
                    Facts.False(n);
                    return 0;
                }
            }
            """;
        var diags = (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()))
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        AssertReported(diags, "VER006", "`Facts.False(...)` is a `[Ghost]` member");
    }

    [Fact]
    public async Task LemmaOfAnotherAssembly_IsAssumed_AndItsPreconditionsChecked()
    {
        var library = """
            using System.Diagnostics;
            using Verifiable.Contracts;
            namespace Lib;
            [Verifiable]
            public static class Facts
            {
            """ + Triangle + """
            }
            """;
        var source = """
            using Verifiable.Contracts;
            namespace Sample;
            [Verifiable]
            public static class L
            {
                public static long Closed(int n)
                {
                    Spec.Requires(n >= 0 && n <= 10000);
                    Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k));
                    Lib.Facts.Triangle(n);
                    return (long)n * (n - 1) / 2;
                }
                public static int Outside(int n)
                {
                    Spec.Requires(n >= -1 && n <= 10000);
                    Lib.Facts.Triangle(n);
                    return n;
                }
            }
            """;
        var diags = (await AnalyzerTestHarness.AnalyzeWithReferencesAsync(source,
                [AnalyzerTestHarness.CompileLibraryReference(library, "Lib")], null, null,
                new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()))
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(diags.Count == 1 && diags[0].GetMessage().Contains("Precondition of L.Outside"), Show(diags));
    }

    [Fact]
    public async Task SortednessLemma_ByInduction_IsProved()
    {
        AssertProved(await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void SortedApart(ImmutableArray<int> xs, int i, int j)
            {
                Spec.Requires(!xs.IsDefault && 0 <= i && i <= j && j < xs.Length &&
                    Spec.ForAll(0, xs.Length - 1, k => xs[k] <= xs[k + 1]));
                Spec.Decreases(j - i);
                Spec.Ensures(xs[i] <= xs[j]);
                if (i < j) SortedApart(xs, i, j - 1);
            }
            public static bool FirstIsSmallest(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length > 0 && Spec.ForAll(0, xs.Length - 1, k => xs[k] <= xs[k + 1]));
                Spec.Ensures<bool>(r => r);
                SortedApart(xs, 0, xs.Length - 1);
                return xs[0] <= xs[xs.Length - 1];
            }
            """));
    }

    [Fact]
    public async Task SumBoundLemma_ByInduction_IsProved_AndCombines()
    {
        AssertProved(await AnalyzeAsync(Bounded + """
            public static long Halves(ImmutableArray<int> xs, int k)
            {
                Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100));
                Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => (long)xs[i]));
                Bounded(xs, 0, k);
                Bounded(xs, k, xs.Length);
                return Spec.Sum(0, k, i => (long)xs[i]) + Spec.Sum(k, xs.Length, i => (long)xs[i]);
            }
            """));
    }

    // ----- Spec.Sum laws ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SplitLaw_ProvesARangeSplitInTwo()
    {
        AssertProved(await AnalyzeAsync(Bounded + """
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void SplitAt(ImmutableArray<int> xs, int k)
            {
                Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100));
                Spec.Ensures(Spec.Sum(0, xs.Length, i => (long)xs[i]) == Spec.Sum(0, k, i => (long)xs[i]) + Spec.Sum(k, xs.Length, i => (long)xs[i]));
                Bounded(xs, 0, k);
                Bounded(xs, k, xs.Length);
            }
            """));
    }

    [Theory]
    [InlineData("Spec.Sum(k + 1, xs.Length, i => (long)xs[i])")]
    [InlineData("Spec.Sum(k, xs.Length - 1, i => (long)xs[i])")]
    public async Task SplitLaw_DoesNotProveAMisjoinedSplit(string second)
    {
        var errors = await AnalyzeAsync(Bounded + $$"""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void SplitAt(ImmutableArray<int> xs, int k)
            {
                Spec.Requires(!xs.IsDefault && 0 <= k && k < xs.Length && xs.All(x => x >= 0 && x <= 100));
                Spec.Ensures(Spec.Sum(0, xs.Length, i => (long)xs[i]) == Spec.Sum(0, k, i => (long)xs[i]) + {{second}});
                Bounded(xs, 0, k);
                Bounded(xs, k + 1, xs.Length);
                Bounded(xs, k, xs.Length - 1);
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.SplitAt");
    }

    [Fact]
    public async Task SplitLaw_NeedsTheMiddleInsideTheRange()
    {
        // With k past the end, Sum(0, k) has more terms than Sum(0, n) and Sum(k, n) is empty.
        var errors = await AnalyzeAsync("""
            public static long Split(int n, int k)
            {
                Spec.Requires(n >= 0 && n <= 1000 && k >= 0 && k <= n + 1);
                Spec.Ensures<long>(r => r == Spec.Sum(0, n, i => (long)i));
                return Spec.Sum(0, k, i => (long)i) + Spec.Sum(k, n, i => (long)i);
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Split");
    }

    [Fact]
    public async Task SplitLaw_HoldsForADecimalSumThatNeverRounds()
    {
        // Integer terms of a decimal sum: every partial sum is a whole number well inside decimal, so + is exact.
        AssertProved(await AnalyzeAsync("""
            [Ghost, Conditional("VERIFIABLE_SPEC")]
            public static void Bounded(ImmutableArray<int> xs, int s, int e)
            {
                Spec.Requires(!xs.IsDefault && 0 <= s && s <= e && e <= xs.Length && xs.All(x => x >= 0 && x <= 100));
                Spec.Decreases(e - s);
                Spec.Ensures(Spec.Sum(s, e, i => (decimal)xs[i]) >= 0 && Spec.Sum(s, e, i => (decimal)xs[i]) <= 100m * (e - s));
                if (s < e) Bounded(xs, s, e - 1);
            }
            public static decimal Halves(ImmutableArray<int> xs, int k)
            {
                Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length && xs.All(x => x >= 0 && x <= 100));
                Spec.Ensures<decimal>(r => r == Spec.Sum(0, xs.Length, i => (decimal)xs[i]));
                Bounded(xs, 0, k);
                Bounded(xs, k, xs.Length);
                return Spec.Sum(0, k, i => (decimal)xs[i]) + Spec.Sum(k, xs.Length, i => (decimal)xs[i]);
            }
            """));
    }

    [Fact]
    public async Task SplitLaw_IsNotStatedForADecimalSumThatMayRound()
    {
        // False on every runtime: Sum(0, 3) of [1e28, 0.5, 0.5] is 1e28 (each 0.5 is rounded away), but
        // Sum(0, 1) + Sum(1, 3) is 1e28 + 1.
        var errors = await AnalyzeAsync("""
            public static decimal Split(ImmutableArray<decimal> xs, int k)
            {
                Spec.Requires(!xs.IsDefault && 0 <= k && k <= xs.Length);
                Spec.Ensures<decimal>(r => r == Spec.Sum(0, xs.Length, i => xs[i]));
                return Spec.Sum(0, k, i => xs[i]) + Spec.Sum(k, xs.Length, i => xs[i]);
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Split");
    }

    // Constant ranges are unfolded completely, so each sum below is its exact sequence of rounded additions; the split
    // law or the countdown step, if it were stated for these sums, would make the false claims below provable.
    [Theory]
    [InlineData("double")]
    [InlineData("float")]
    public async Task SplitLaw_IsNotStatedForFloatingPointSums(string type)
    {
        // False on every runtime: Sum(0, 3) of [1e16, 1, 1] is 1e16 (each 1 is rounded away), but
        // Sum(0, 1) + Sum(1, 3) is 1e16 + 2; for float, the same with 2^24.
        var errors = await AnalyzeAsync($$"""
            public static {{type}} Split(ImmutableArray<{{type}}> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length == 3);
                Spec.Ensures<{{type}}>(r => r == Spec.Sum(0, 3, i => xs[i]));
                return Spec.Sum(0, 1, i => xs[i]) + Spec.Sum(1, 3, i => xs[i]);
            }
            """);
        AssertNotProved(errors, "L.Split");
    }

    [Theory]
    [InlineData("double")]
    [InlineData("float")]
    public async Task CountdownStep_IsNotStatedForFloatingPointSums(string type)
    {
        var errors = await AnalyzeAsync($$"""
            public static {{type}} First(ImmutableArray<{{type}}> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length == 3);
                Spec.Ensures<{{type}}>(r => r == Spec.Sum(0, 3, i => xs[i]));
                return xs[0] + Spec.Sum(1, 3, i => xs[i]);
            }
            """);
        AssertNotProved(errors, "L.First");
    }

    private const string CountDown = """
        public static long Total(ImmutableArray<int> xs)
        {
            Spec.Requires(!xs.IsDefault && xs.Length <= 1000 && xs.All(x => x >= -1000 && x <= 1000));
            Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => (long)xs[i]));
            long total = 0;
            int j = xs.Length;
            while (j > 0)
            {
                Spec.LoopInvariant(0 <= j && j <= xs.Length && total >= -1000L * (xs.Length - j) && total <= 1000L * (xs.Length - j) &&
                    total == Spec.Sum(START, xs.Length, i => (long)xs[i]));
                Spec.Decreases(j);
                j--;
                total += xs[j];
            }
            return total;
        }
        """;

    [Fact]
    public async Task CountdownLoop_IsProved_ByTheStepAtTheStart() =>
        AssertProved(await AnalyzeAsync(CountDown.Replace("START", "j")));

    [Fact]
    public async Task CountdownLoop_WithAnOffByOneInvariant_IsRefuted()
    {
        var errors = await AnalyzeAsync(CountDown.Replace("START", "j + 1"));
        AssertReported(errors, "VER102", "LoopInvariant");
    }

    [Fact]
    public async Task CountdownLoop_IsProved_WithBitVectors()
    {
        AssertProved(await AnalyzeAsync("""
            public static long Count(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000);
                Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)(k % 2)));
                long total = 0;
                var j = n;
                while (j > 0)
                {
                    Spec.LoopInvariant(j >= 0 && j <= n && total >= 0 && total <= n - j && total == Spec.Sum(j, n, k => (long)(k % 2)));
                    Spec.Decreases(j);
                    j--;
                    total += j % 2;
                }
                return total;
            }
            """, "[CheckedArithmetic]"));
    }

    [Fact]
    public async Task CountdownStep_IsNotStatedForADecimalSumThatMayRound()
    {
        var errors = await AnalyzeAsync("""
            public static decimal Total(ImmutableArray<decimal> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 1);
                Spec.Ensures<decimal>(r => r == Spec.Sum(1, xs.Length, i => xs[i]));
                return Spec.Sum(0, xs.Length, i => xs[i]) - xs[0];
            }
            """);
        AssertReported(errors, "VER102", "Postcondition of L.Total");
    }
}
