using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The sequence operations of <c>ImmutableArray&lt;T&gt;</c> and <c>ImmutableList&lt;T&gt;</c> (#202, part 1): searching with the
/// default comparer, ranges with their bounds, concatenation, removal, and the conversions between the two.
/// </summary>
public class ImmutableSequenceOperationTests
{
    private static async Task<Diagnostic[]> RunAsync(string body, string mode = "")
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;

            namespace Sample;

            public sealed record Point(int X, int Y);

            [Verifiable]{{mode}}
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
    public async Task IndexOf_FindsTheFirstEqualItem()
    {
        AssertProved(await RunAsync("""
            public static int F()
            {
                Spec.Ensures<int>(r => r == 1, "The first 2 is at 1.");
                return ImmutableArray.Create(1, 2, 3, 2).IndexOf(2);
            }

            public static int G()
            {
                Spec.Ensures<int>(r => r == 3, "The last 2 is at 3.");
                return ImmutableList.Create(1, 2, 3, 2).LastIndexOf(2);
            }

            public static int H()
            {
                Spec.Ensures<int>(r => r == -1, "No 9.");
                return ImmutableList.Create(1, 2, 3, 2).IndexOf(9);
            }
            """));
    }

    [Fact]
    public async Task IndexOf_IsNotTheLastIndex()
    {
        AssertRejected(await RunAsync("""
            public static int F()
            {
                Spec.Ensures<int>(r => r == 3, "Wrong: IndexOf finds the first.");
                return ImmutableArray.Create(1, 2, 3, 2).IndexOf(2);
            }
            """), "Wrong");
    }

    [Fact]
    public async Task IndexOf_OnAParameter_IsAnIndexOfAnEqualItem()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableList<int> xs, int v)
            {
                Spec.Ensures<int>(r => r == -1 || (r >= 0 && r < xs.Count && xs[r] == v), "an index of v, or -1");
                Spec.Ensures<int>(r => (r == -1) == !xs.Contains(v), "-1 exactly when v is not there");
                return xs.IndexOf(v);
            }
            """));
    }

    [Fact]
    public async Task Contains_DoubleUsesEquals_NaNIsFound()
    {
        AssertProved(await RunAsync("""
            public static bool F()
            {
                Spec.Ensures<bool>(r => r, "double.Equals finds NaN.");
                return ImmutableArray.Create(0.0, double.NaN).Contains(double.NaN);
            }

            public static bool G()
            {
                Spec.Ensures<bool>(r => r, "double.Equals finds 0.0 under -0.0.");
                return ImmutableList.Create(0.0).Contains(-0.0);
            }
            """));
    }

    [Fact]
    public async Task Contains_RecordsCompareByValue()
    {
        AssertProved(await RunAsync("""
            public static bool F(int x)
            {
                Spec.Ensures<bool>(r => r, "a record equal by value is found");
                return ImmutableList.Create(new Point(x, 1)).Contains(new Point(x, 1));
            }
            """));
    }

    [Fact]
    public async Task Contains_OnAClassWithReferenceEquality_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public sealed class Box { public int V { get; init; } }
            public static bool F(ImmutableList<Box> xs, Box b) => xs.Contains(b);
            """), "compared by reference");
    }

    [Fact]
    public async Task SetAndDictionaryKeys_OfATypeParameter_AreRefused()
    {
        // #202: a key of type T could be a class compared by reference, a double or a DateTimeOffset, whose equality the map's SMT keys do not hold.
        AssertRejected(await RunAsync("""
            public static bool F<T>(ImmutableHashSet<T> xs, T b) => xs.Contains(b);
            """), "type parameter");
        AssertRejected(await RunAsync("""
            public static bool F<T>(ImmutableDictionary<T, int> xs, T b) => xs.ContainsKey(b);
            """), "type parameter");
    }

    [Fact]
    public async Task Contains_OnATypeParameter_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public static bool F<T>(ImmutableList<T> xs, T b) => xs.Contains(b);
            """), "type parameter");
    }

    [Fact]
    public async Task DefaultArray_Search_IsRejected()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableArray<int> xs) => xs.Contains(1);
            """), "must not be default");
    }

    [Fact]
    public async Task Slice_AndGetRange_HaveBounds()
    {
        AssertProved(await RunAsync("""
            public static ImmutableArray<int> F(ImmutableArray<int> xs, int i, int n)
            {
                Spec.Requires(!xs.IsDefault && i >= 0 && n >= 0 && i <= xs.Length - n, "in range");
                Spec.Ensures<ImmutableArray<int>>(r => r.Length == n && (n == 0 || r[0] == xs[i]), "the slice");
                return xs.Slice(i, n);
            }

            public static ImmutableList<int> G(ImmutableList<int> xs)
            {
                Spec.Requires(xs.Count >= 3, "three");
                Spec.Ensures<ImmutableList<int>>(r => r.Count == 2 && r[0] == xs[1] && r[1] == xs[2], "items 1 and 2");
                return xs.GetRange(1, 2);
            }
            """));
        AssertRejected(await RunAsync("""
            public static ImmutableArray<int> F(ImmutableArray<int> xs, int i)
            {
                Spec.Requires(!xs.IsDefault && i >= 0, "in range?");
                return xs.Slice(i, 1);
            }
            """), "Range within the sequence");
    }

    [Fact]
    public async Task RemoveRange_AndRemove_AndClear()
    {
        AssertProved(await RunAsync("""
            public static ImmutableList<int> F()
            {
                Spec.Ensures<ImmutableList<int>>(r => r.Count == 2 && r[0] == 1 && r[1] == 4, "the middle is gone");
                return ImmutableList.Create(1, 2, 3, 4).RemoveRange(1, 2);
            }

            public static ImmutableArray<int> G()
            {
                Spec.Ensures<ImmutableArray<int>>(r => r.Length == 3 && r[0] == 1 && r[1] == 3 && r[2] == 2, "the first 2 is gone");
                return ImmutableArray.Create(1, 2, 3, 2).Remove(2);
            }

            public static ImmutableList<int> H(ImmutableList<int> xs)
            {
                Spec.Requires(!xs.Contains(7), "no 7");
                Spec.Ensures<ImmutableList<int>>(r => r.Count == xs.Count, "nothing removed");
                return xs.Remove(7);
            }

            public static int K(ImmutableArray<int> xs)
            {
                Spec.Ensures<int>(r => r == 0, "Clear is empty, also on a default array");
                return xs.Clear().Length;
            }
            """));
        AssertRejected(await RunAsync("""
            public static ImmutableList<int> F(ImmutableList<int> xs)
            {
                Spec.Ensures<ImmutableList<int>>(r => r.Count == xs.Count - 1, "Wrong: v may be absent");
                return xs.Remove(7);
            }
            """), "Wrong");
    }

    [Fact]
    public async Task AddRange_Concatenates_AndConversionsKeepTheItems()
    {
        AssertProved(await RunAsync("""
            public static ImmutableArray<int> F(ImmutableArray<int> a, ImmutableList<int> b)
            {
                Spec.Requires(!a.IsDefault && a.Length == 1 && b.Count == 1, "one each");
                Spec.Ensures<ImmutableArray<int>>(r => r.Length == 2 && r[0] == a[0] && r[1] == b[0], "a then b");
                return a.AddRange(b);
            }

            public static ImmutableList<int> G(ImmutableArray<int> a)
            {
                Spec.Requires(!a.IsDefault, "an array");
                Spec.Ensures<ImmutableList<int>>(r => r.Count == a.Length && (a.Length == 0 || r[0] == a[0]), "the same items");
                return a.ToImmutableList();
            }

            public static ImmutableArray<int> H(ImmutableList<int> l)
            {
                Spec.Requires(l.Count <= 1000, "an array holds at most Array.MaxLength items");
                Spec.Ensures<ImmutableArray<int>>(r => !r.IsDefault && r.Length == l.Count, "the same items");
                return ImmutableArray.CreateRange(l);
            }
            """));
        AssertRejected(await RunAsync("""
            public static ImmutableList<int> F(ImmutableArray<int> a) => ImmutableList<int>.Empty.AddRange(a);
            """), "must not be default");
        AssertRejected(await RunAsync("""
            public static ImmutableList<int> F(ImmutableList<int>? a) => ImmutableList.CreateRange(a!);
            """), "non-null");
    }

    [Fact]
    public async Task AnyEnumerableArgument_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public static ImmutableList<int> F(IEnumerable<int> a) => ImmutableList.CreateRange(a);
            """), "VER006");
    }

    [Fact]
    public async Task IndexOf_InsideAQuantifiedLambda_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableList<int> xs, ImmutableList<int> ys) => xs.All(x => ys.IndexOf(x) >= 0);
            """), "inside a quantified lambda");
    }

    [Fact]
    public async Task Contains_InsideAQuantifiedLambda_IsModelled()
    {
        AssertProved(await RunAsync("""
            public static bool F(ImmutableList<int> xs)
            {
                Spec.Ensures<bool>(r => r, "every item of xs is in xs");
                return xs.All(x => xs.Contains(x));
            }
            """));
    }

    public static TheoryData<string> AllModes() => new(["", "[CheckedArithmetic]", "[UncheckedArithmetic]"]);

    [Theory, MemberData(nameof(AllModes))]
    public async Task Indexes_AndRanges_InEveryArithmeticMode(string mode)
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableList<int> xs, int v)
            {
                Spec.Ensures<int>(r => r >= -1 && r < xs.Count, "an index or -1");
                return xs.LastIndexOf(v);
            }

            public static int G()
            {
                Spec.Ensures<int>(r => r == -1, "not there");
                return ImmutableArray.Create(1, 2).IndexOf(3);
            }

            public static int H(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length >= 2, "two");
                Spec.Ensures<int>(r => r == xs.Length - 2, "two fewer");
                return xs.RemoveRange(0, 2).Length;
            }
            """, mode));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int> xs, int v)
            {
                Spec.Ensures<int>(r => r >= 0, "Wrong: -1 when absent");
                return xs.IndexOf(v);
            }
            """, mode), "Wrong");
    }
}
