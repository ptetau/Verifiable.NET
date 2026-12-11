using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Pure LINQ over immutable sequences (#202, part 4): element access with its obligations, the index-moving steps, Distinct, Min,
/// Max and Sum with its checked partial sums.
/// </summary>
public class ImmutableLinqOperatorTests
{
    private static async Task<Diagnostic[]> RunAsync(string body)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;

            namespace Sample;

            [Verifiable]
            public static class C
            {
                {{body}}
            }
            """;
        return (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer())).ToArray();
    }

    private static string Show(Diagnostic[] d) => string.Join("\n", d.Where(x => x.Severity >= DiagnosticSeverity.Warning).Select(x => x.ToString()));

    private static void AssertProved(Diagnostic[] d) =>
        Assert.False(d.Any(x => x.Severity == DiagnosticSeverity.Error || x.Id is "VER101" or "VER106" or "VER103"), Show(d));

    private static void AssertRejected(Diagnostic[] d, string messagePart) =>
        Assert.True(d.Any(x => x.Severity == DiagnosticSeverity.Error && (x.Id == messagePart || x.GetMessage().Contains(messagePart))), Show(d));

    [Fact]
    public async Task ACountAfterAFailedRemoveAt_DoesNotHideTheFailure()
    {
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs)
            {
                Spec.Ensures<int>(r => r >= 0, "a count");
                return xs.RemoveAt(0).Count(x => x > 0);
            }
            """), "RemoveAt");
    }

    [Fact]
    public async Task ElementAccess_AndItsObligations()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 2 && xs.All(x => x >= 0 && x <= 1000), "two small");
                Spec.Ensures<int>(r => r == xs[0] + xs[xs.Length - 1] + xs[1], "first, last, at 1");
                return xs.First() + xs.Last() + xs.ElementAt(1);
            }

            public static int G(ImmutableList<int> xs)
            {
                Spec.Ensures<int>(r => xs.Count == 0 ? r == 0 : r == xs[0], "first or default");
                return xs.FirstOrDefault();
            }

            public static int H(ImmutableList<int> xs)
            {
                Spec.Requires(xs.Any(x => x > 5), "one above 5");
                Spec.Ensures<int>(r => r > 5, "the first above 5");
                return xs.First(x => x > 5);
            }

            public static int K(int a, int b)
            {
                Spec.Requires(a != b, "different");
                Spec.Ensures<int>(r => r == b, "the only one equal to b");
                return ImmutableList.Create(a, b).Single(x => x == b);
            }

            public static int L(int a)
            {
                Spec.Ensures<int>(r => r == a, "the last one above -1");
                return ImmutableArray.Create(a, -5, a).Last(x => x == a);
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs) => xs.First();
            """), "not empty");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs) => xs.Single(x => x > 0);
            """), "exactly one");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs) => xs.SingleOrDefault();
            """), "at most one");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableArray<int> xs, int i)
            {
                Spec.Requires(!xs.IsDefault && i >= 0, "an index");
                return xs.ElementAt(i);
            }
            """), "Index within");
    }

    [Fact]
    public async Task IndexMovingSteps()
    {
        AssertProved(await RunAsync("""
            public static int F(int a, int b, int c)
            {
                Spec.Ensures<int>(r => r == c, "the last of the reversed");
                return ImmutableArray.Create(a, b, c).Reverse().First();
            }

            public static int G(ImmutableArray<int> xs, int n)
            {
                Spec.Requires(!xs.IsDefault, "set");
                Spec.Ensures<int>(r => r == (n <= 0 ? 0 : n < xs.Length ? n : xs.Length), "Take clamps");
                return xs.Take(n).Count();
            }

            public static int H(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 3, "three");
                Spec.Ensures<int>(r => r == xs[2], "Skip(2) starts at 2");
                return xs.Skip(2).First();
            }

            public static int K(int a, int b)
            {
                Spec.Ensures<int>(r => r == 4, "two and one, plus one each end");
                return ImmutableList.Create(a, b).Concat(ImmutableArray.Create(a)).Append(b).Prepend(a).Count() - 1;
            }

            public static bool M(int a, int b)
            {
                Spec.Ensures<bool>(r => r, "pairs");
                var z = ImmutableList.Create(a, b).Zip(ImmutableList.Create(b)).ToImmutableArray();
                return z.Length == 1 && z[0].First == a && z[0].Second == b;
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs) => xs.Where(x => x > 0).Take(2).Count();
            """), "after Where");
    }

    [Fact]
    public async Task Distinct_KeepsTheFirstOfEqualItems()
    {
        AssertProved(await RunAsync("""
            public static int F(int a)
            {
                Spec.Requires(a < 1000, "small");
                Spec.Ensures<int>(r => r == 2, "two distinct");
                return ImmutableArray.Create(a, a + 1, a).Distinct().Count();
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs)
            {
                Spec.Ensures<int>(r => r == xs.Count, "Wrong: items may repeat");
                return xs.Distinct().Count();
            }
            """), "Wrong");
    }

    [Fact]
    public async Task MinMax_NeedANonEmptySequence()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableList<int> xs)
            {
                Spec.Requires(xs.Count > 0, "something");
                Spec.Ensures<int>(r => xs.All(x => r <= x) && xs.Any(x => x == r), "the least");
                return xs.Min();
            }

            public static long G(int a)
            {
                Spec.Ensures<long>(r => r == (a > 3 ? a : 3), "the greatest");
                return ImmutableArray.Create(3L, a).Max();
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs) => xs.Max();
            """), "not empty");
        AssertRejected(await RunAsync("""
            public static double F(ImmutableList<double> xs) => xs.Max();
            """), "VER101");
    }

    [Fact]
    public async Task Sum_ChecksEachPartialSum()
    {
        AssertProved(await RunAsync("""
            public static int F(int a, int b)
            {
                Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "small");
                Spec.Ensures<int>(r => r == a + b + 1, "known items");
                return ImmutableList.Create(a, b, 1).Sum();
            }

            public static int G(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 100 && xs.All(x => x >= -1000 && x <= 1000), "small items");
                Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Length, i => xs[i]), "the sum Spec.Sum states");
                return xs.Sum();
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(int a)
            {
                Spec.Requires(a > 0, "positive");
                return ImmutableList.Create(int.MaxValue, a, -a).Sum();
            }
            """), "partial sum");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs) => xs.Sum();
            """), "partial sum");
    }

    [Fact]
    public async Task Queries_MadeIntoSequences()
    {
        AssertProved(await RunAsync("""
            public static ImmutableArray<int> F(ImmutableList<int> xs)
            {
                Spec.Requires(xs.Count <= 1000, "an array holds at most Array.MaxLength items");
                Spec.Ensures<ImmutableArray<int>>(r => r.Length == xs.Count && (xs.Count == 0 || r[0] == (xs[0] < 1000 ? xs[0] + 1 : 0)), "mapped in order");
                return xs.Select(x => x < 1000 ? x + 1 : 0).ToImmutableArray();
            }

            public static ImmutableList<int> G(ImmutableList<int> xs)
            {
                Spec.Ensures<ImmutableList<int>>(r => r.All(x => x > 0) && r.Count == xs.Count(x => x > 0), "only the positive ones, all of them");
                return xs.Where(x => x > 0).ToImmutableList();
            }
            """));
    }
}
