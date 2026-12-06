using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>ImmutableDictionary</c> and <c>ImmutableHashSet</c> (#202, part 2): emptiness, <c>Clear</c>, <c>TryGetValue</c> into an out local,
/// <c>GetValueOrDefault</c>, the bulk updates <c>SetItems</c> and <c>RemoveRange</c>, and the set algebra.
/// </summary>
public class ImmutableMapAndSetTests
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
            public readonly record struct Holder(ImmutableDictionary<int, int> Map);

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
    public async Task IsEmpty_AndClear()
    {
        AssertProved(await RunAsync("""
            public static bool F(ImmutableDictionary<int, int> d)
            {
                Spec.Ensures<bool>(r => r == (d.Count == 0), "empty when no entries");
                return d.IsEmpty;
            }

            public static bool G(ImmutableHashSet<int> s, int x)
            {
                Spec.Requires(s.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Ensures<bool>(r => r, "a cleared set is empty and holds nothing");
                var c = s.Clear();
                return c.IsEmpty && !c.Contains(x);
            }

            public static bool H(ImmutableDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<bool>(r => r, "a non-empty map with the default comparers clears to Empty");
                return new Holder(d.SetItem(1, 1).Clear()) == new Holder(ImmutableDictionary<int, int>.Empty);
            }
            """));
        // #267: Clear returns the map itself when it is empty (one a builder emptied is not Empty), and keeps a map's comparers.
        AssertRejected(await RunAsync("""
            public static bool H(ImmutableDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<bool>(r => r, "Wrong: an empty map need not be Empty");
                return new Holder(d.Clear()) == new Holder(ImmutableDictionary<int, int>.Empty);
            }
            """), "Wrong");
        AssertRejected(await RunAsync("""
            public static bool H(ImmutableDictionary<int, int> d)
            {
                Spec.Ensures<bool>(r => r, "Wrong: a map with another comparer clears to a map with that comparer");
                return new Holder(d.SetItem(1, 1).Clear()) == new Holder(ImmutableDictionary<int, int>.Empty);
            }
            """), "Wrong");
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<int> s)
            {
                Spec.Ensures<bool>(r => r, "Wrong: not every set is empty");
                return s.IsEmpty;
            }
            """), "Wrong");
    }

    [Fact]
    public async Task TryGetValue_BindsTheOutLocal()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableDictionary<string, int> d, string k)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<string>.Default, "the default comparer");
                Spec.Requires(k != null, "a key");
                Spec.Ensures<int>(r => d.ContainsKey(k) ? r == d[k] : r == -1, "the value, or -1");
                if (d.TryGetValue(k, out var v)) return v;
                return -1;
            }

            public static int G()
            {
                Spec.Ensures<int>(r => r == 0, "default when absent");
                ImmutableDictionary<int, int>.Empty.TryGetValue(1, out var v);
                return v;
            }
            """));
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableDictionary<string, int> d, string? k) => d.TryGetValue(k!, out _);
            """), "non-null");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Ensures<int>(r => r != 0, "Wrong: the value may be 0, or absent");
                d.TryGetValue(1, out var v);
                return v;
            }
            """), "Wrong");
    }

    [Fact]
    public async Task RecordClassKey_MayBeNull()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableDictionary<Point, int> d, Point? p) => d.ContainsKey(p!);
            """), "non-null");
    }

    [Fact]
    public async Task SetItems_AndRemoveRange()
    {
        AssertProved(await RunAsync("""
            public static ImmutableDictionary<int, int> F(ImmutableDictionary<int, int> d, ImmutableDictionary<int, int> e, int k)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "d: the default comparers");
                Spec.Requires(e.KeyComparer == EqualityComparer<int>.Default, "e: the default key comparer");
                Spec.Ensures<ImmutableDictionary<int, int>>(r => r.ContainsKey(k) == (d.ContainsKey(k) || e.ContainsKey(k)), "the keys of both");
                Spec.Ensures<ImmutableDictionary<int, int>>(r => !e.ContainsKey(k) || r[k] == e[k], "the items win");
                Spec.Ensures<ImmutableDictionary<int, int>>(r => e.ContainsKey(k) || !d.ContainsKey(k) || r[k] == d[k], "the rest stays");
                return d.SetItems(e);
            }

            public static int G(int x)
            {
                Spec.Ensures<int>(r => r == 6, "two new keys, then a replaced one (a count is known when the keys are all new or all there)");
                var d = ImmutableDictionary<int, int>.Empty.Add(1, 1).Add(2, 2);
                var e = d.SetItems(ImmutableDictionary<int, int>.Empty.Add(3, x).Add(4, x));
                return e.Count + d.SetItems(ImmutableDictionary<int, int>.Empty.Add(2, x)).Count;
            }

            public static int H()
            {
                Spec.Ensures<int>(r => r == 1, "two of three keys removed, one of them twice");
                var d = ImmutableDictionary<int, int>.Empty.Add(1, 1).Add(2, 2).Add(3, 3);
                return d.RemoveRange(ImmutableArray.Create(1, 3, 3, 9)).Count;
            }
            """));
        AssertRejected(await RunAsync("""
            public static ImmutableDictionary<int, int> F(ImmutableDictionary<int, int> d, ImmutableArray<int> keys) => d.RemoveRange(keys);
            """), "must not be default");
    }

    [Fact]
    public async Task SetAlgebra_MembersAndCounts()
    {
        AssertProved(await RunAsync("""
            public static bool F(ImmutableHashSet<int> a, ImmutableHashSet<int> b, int x)
            {
                Spec.Requires(a.KeyComparer == EqualityComparer<int>.Default && b.KeyComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<bool>(r => r, "the members of each");
                return a.Union(b).Contains(x) == (a.Contains(x) || b.Contains(x)) &&
                       a.Intersect(b).Contains(x) == (a.Contains(x) && b.Contains(x)) &&
                       a.Except(b).Contains(x) == (a.Contains(x) && !b.Contains(x)) &&
                       a.SymmetricExcept(b).Contains(x) == (a.Contains(x) != b.Contains(x));
            }

            public static bool G(ImmutableHashSet<int> a, ImmutableHashSet<int> b)
            {
                Spec.Requires(a.KeyComparer == EqualityComparer<int>.Default && b.KeyComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<bool>(r => r, "subsets");
                return a.Intersect(b).IsSubsetOf(a) && a.Union(b).IsSupersetOf(b) && a.SetEquals(a) && !a.IsProperSubsetOf(a);
            }

            public static int H()
            {
                Spec.Ensures<int>(r => r == 13, "the counts of the algebra");
                var a = ImmutableHashSet<int>.Empty.Add(1).Add(2);
                var b = ImmutableHashSet<int>.Empty.Add(3);
                return a.Union(b).Count * 4 + a.Intersect(b).Count + a.Except(b).Count * 0 + (a.Overlaps(b) ? 100 : 0) + 1;
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableHashSet<int> a, ImmutableHashSet<int> b)
            {
                Spec.Requires(a.KeyComparer == EqualityComparer<int>.Default && b.KeyComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<int>(r => r == a.Count + b.Count, "Wrong: they may share members");
                return a.Union(b).Count;
            }
            """), "Wrong");
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<int> a, ImmutableList<int> b) => a.IsSubsetOf(b);
            """), "ImmutableHashSet");
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<int> a, ImmutableHashSet<int>? b) => a.Overlaps(b!);
            """), "non-null");
    }

    [Fact]
    public async Task SetAlgebra_OnDateTimeOffsetMembers_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<DateTimeOffset> a, ImmutableHashSet<DateTimeOffset> b) => a.Overlaps(b);
            """), "instants");
    }

    [Fact]
    public async Task ANullableLocal_UnderTheNullForgivingOperator_MayStillBeNull()
    {
        AssertRejected(await RunAsync("""
            public static int F(bool none)
            {
                ImmutableList<int>? l = none ? null : ImmutableList<int>.Empty;
                return l!.Count;
            }
            """), "non-null");
        AssertRejected(await RunAsync("""
            public static bool F(bool none)
            {
                ImmutableHashSet<int>? other = none ? null : ImmutableHashSet<int>.Empty;
                return ImmutableHashSet<int>.Empty.Overlaps(other!);
            }
            """), "non-null");
    }
}
