using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// <c>ImmutableStack</c>, <c>ImmutableQueue</c> and the sorted collections (#202, part 3): last in first out, first in first out, the
/// non-empty obligations, and sorted collections only where <c>Comparer&lt;T&gt;.Default</c> is exact.
/// </summary>
public class ImmutableStackQueueSortedTests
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

            public enum Level { Low = 1, High = 9 }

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
    public async Task Stack_IsLastInFirstOut_AndQueue_FirstInFirstOut()
    {
        AssertProved(await RunAsync("""
            public static int F(int a, int b)
            {
                Spec.Ensures<int>(r => r == b, "the last pushed is on top");
                return ImmutableStack<int>.Empty.Push(a).Push(b).Peek();
            }

            public static int G(int a, int b)
            {
                Spec.Ensures<int>(r => r == a, "the first enqueued is in front");
                return ImmutableQueue<int>.Empty.Enqueue(a).Enqueue(b).Peek();
            }

            public static int H(int a, int b)
            {
                Spec.Ensures<int>(r => r == b, "after one Dequeue, the second");
                return ImmutableQueue<int>.Empty.Enqueue(a).Enqueue(b).Dequeue().Peek();
            }

            public static bool K(int a)
            {
                Spec.Ensures<bool>(r => r, "push then pop is empty again");
                return ImmutableStack<int>.Empty.Push(a).Pop().IsEmpty && ImmutableQueue<int>.Empty.Enqueue(a).Clear().IsEmpty;
            }
            """));
    }

    [Fact]
    public async Task Pop_Peek_Dequeue_NeedANonEmptyCollection()
    {
        AssertRejected(await RunAsync("""
            public static ImmutableStack<int> F(ImmutableStack<int> s) => s.Pop();
            """), "not empty");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableQueue<int> q) => q.Peek();
            """), "not empty");
        AssertProved(await RunAsync("""
            public static int F(ImmutableQueue<int> q)
            {
                Spec.Requires(!q.IsEmpty, "something queued");
                return q.Dequeue().IsEmpty ? q.Peek() : 0;
            }
            """));
    }

    [Fact]
    public async Task SortedSet_MinMax_AndMembers()
    {
        AssertProved(await RunAsync("""
            public static int F(int a)
            {
                Spec.Requires(a > 5 && a < 1000, "above the others");
                Spec.Ensures<int>(r => r == a * 10 + 3, "max and min");
                var s = ImmutableSortedSet<int>.Empty.Add(3).Add(a).Add(5);
                return s.Max * 10 + s.Min;
            }

            public static int G()
            {
                Spec.Ensures<int>(r => r == 0, "Min of an empty set is default");
                return ImmutableSortedSet<int>.Empty.Min;
            }

            public static bool H(ImmutableSortedSet<long> s, long x)
            {
                Spec.Requires(s.KeyComparer == Comparer<long>.Default, "the default order");
                Spec.Requires(s.Contains(x), "a member");
                Spec.Ensures<bool>(r => r, "within its bounds");
                return s.Min <= x && x <= s.Max;
            }

            public static Level K()
            {
                Spec.Ensures<Level>(r => r == Level.High, "enums by value");
                return ImmutableSortedSet<Level>.Empty.Add(Level.High).Add(Level.Low).Max;
            }
            """));
    }

    [Fact]
    public async Task SortedDictionary_IsAMap()
    {
        AssertProved(await RunAsync("""
            public static int F(int v)
            {
                Spec.Requires(v < 1000, "small");
                Spec.Ensures<int>(r => r == v + 1, "lookups");
                var d = ImmutableSortedDictionary<int, int>.Empty.Add(2, v).SetItem(3, 1);
                return d.TryGetValue(2, out var x) ? x + d[3] + (d.ContainsKey(4) ? 100 : 0) : -1;
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableSortedDictionary<int, int> d) => d[1];
            """), "Dictionary key exists");
    }

    [Fact]
    public async Task SortedCollections_OfStrings_AreRefused()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableSortedSet<string> s) => s.Contains("a");
            """), "culture");
        AssertRejected(await RunAsync("""
            public static string F(ImmutableSortedSet<string> s) => s.Max!;
            """), "culture");
        AssertRejected(await RunAsync("""
            public static int F(ImmutableSortedDictionary<string, int> d) => d.ContainsKey("a") ? 1 : 0;
            """), "culture");
        AssertRejected(await RunAsync("""
            public static double F(ImmutableSortedSet<double> s) => s.Min;
            """), "Comparer");
    }

    [Fact]
    public async Task StacksAndQueues_AreComparedByReference_AndRefused()
    {
        AssertRejected(await RunAsync("""
            public readonly record struct Holder(ImmutableStack<int> S);
            public static bool F(ImmutableStack<int> s)
            {
                Spec.Ensures<bool>(r => r, "the same stack");
                return new Holder(s) == new Holder(s);
            }
            """), "VER101");
    }
}
