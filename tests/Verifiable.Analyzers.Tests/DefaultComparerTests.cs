using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// #267: an <c>ImmutableHashSet</c>, <c>ImmutableDictionary</c>, <c>ImmutableSortedSet</c> or <c>ImmutableSortedDictionary</c> compares (orders)
/// with the comparer it was built with, and the caller picks it. The model gives a member the default comparer's meaning only for a
/// collection it knows uses that comparer: one built here from <c>Empty</c> or <c>Create()</c>, or one whose comparer a contract or a
/// check states (<c>s.KeyComparer == EqualityComparer&lt;T&gt;.Default</c>).
/// </summary>
public class DefaultComparerTests
{
    private static async Task<Diagnostic[]> RunAsync(string body, string outside = "")
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;

            namespace Sample;

            {{outside}}

            [Verifiable]
            public static class C
            {
                {{body}}
            }
            """;
        return (await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false)).ToArray();
    }

    private static string Show(Diagnostic[] d) => string.Join('\n', d.Where(x => x.Severity >= DiagnosticSeverity.Warning).Select(x => x.ToString()));

    private static void AssertProved(Diagnostic[] d) =>
        Assert.False(d.Any(x => x.Severity == DiagnosticSeverity.Error || x.Id is "VER101" or "VER106" or "VER103"), Show(d));

    private static void AssertRejected(Diagnostic[] d, string messagePart) =>
        Assert.True(d.Any(x => x.Severity == DiagnosticSeverity.Error && (string.Equals(x.Id, messagePart, StringComparison.Ordinal) || x.GetMessage(CultureInfo.InvariantCulture).Contains(messagePart, StringComparison.Ordinal))), Show(d));

    private const string NeedsDefault = "default comparer's answer only";

    [Fact]
    public async Task TheIssueExamples_AreRefused()
    {
        AssertRejected(await RunAsync("""
            public static bool SetCmp(ImmutableHashSet<int> s)
            {
                Spec.Requires(!s.Contains(3), "no 3");
                Spec.Ensures<bool>(r => !r, "Wrong under a parity comparer");
                return s.Add(1).Contains(3);
            }
            """), NeedsDefault);
        AssertRejected(await RunAsync("""
            public static int DictCmp(ImmutableDictionary<int, int> d)
            {
                Spec.Ensures<int>(r => r == 1, "Wrong under a parity comparer");
                return d.SetItem(1, 1).SetItem(3, 2)[1];
            }
            """), NeedsDefault);
        AssertRejected(await RunAsync("""
            public static int SortedMin(ImmutableSortedSet<int> s)
            {
                Spec.Requires(s.Count == 0, "empty");
                Spec.Ensures<int>(r => r == 1, "Wrong under a reversed order");
                return s.Add(1).Add(2).Min;
            }
            """), NeedsDefault);
    }

    [Fact]
    public async Task TheIssueExamples_AreProved_WhenTheComparerIsStated()
    {
        AssertProved(await RunAsync("""
            public static bool SetCmp(ImmutableHashSet<int> s)
            {
                Spec.Requires(s.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Requires(!s.Contains(3), "no 3");
                Spec.Ensures<bool>(r => !r, "3 is still not there");
                return s.Add(1).Contains(3);
            }

            public static int DictCmp(ImmutableDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<int>(r => r == 1, "keys 1 and 3 differ");
                return d.SetItem(1, 1).SetItem(3, 2)[1];
            }

            public static int SortedMin(ImmutableSortedSet<int> s)
            {
                Spec.Requires(Comparer<int>.Default == s.KeyComparer, "the default order");
                Spec.Requires(s.Count == 0, "empty");
                Spec.Ensures<int>(r => r == 1, "the least");
                return s.Add(1).Add(2).Min;
            }

            public static int SortedDict(ImmutableSortedDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == Comparer<int>.Default && d.ValueComparer == EqualityComparer<int>.Default, "the default comparers");
                Spec.Ensures<int>(r => r == 5, "the value set");
                return d.SetItem(2, 5)[2];
            }
            """));
    }

    [Theory]
    [InlineData("ImmutableHashSet<int> c", "c.Contains(1)")]
    [InlineData("ImmutableHashSet<int> c", "c.Add(1)")]
    [InlineData("ImmutableHashSet<int> c", "c.Remove(1)")]
    [InlineData("ImmutableHashSet<int> c", "c.Union(ImmutableHashSet<int>.Empty)")]
    [InlineData("ImmutableHashSet<int> c", "ImmutableHashSet<int>.Empty.Union(c)")]
    [InlineData("ImmutableHashSet<int> c", "c.IsSubsetOf(ImmutableHashSet<int>.Empty)")]
    [InlineData("ImmutableHashSet<int> c", "ImmutableDictionary<int, int>.Empty.RemoveRange(c)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.ContainsKey(1)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.Add(1, 1)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.SetItem(1, 1)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.Remove(1)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.GetValueOrDefault(1)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.TryGetValue(1, out var v)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.SetItems(ImmutableDictionary<int, int>.Empty)")]
    [InlineData("ImmutableDictionary<int, int> c", "ImmutableDictionary<int, int>.Empty.SetItems(c)")]
    [InlineData("ImmutableDictionary<int, int> c", "c.RemoveRange(ImmutableList.Create(1))")]
    [InlineData("ImmutableSortedSet<int> c", "c.Contains(1)")]
    [InlineData("ImmutableSortedSet<int> c", "c.Add(1)")]
    [InlineData("ImmutableSortedSet<int> c", "c.Remove(1)")]
    [InlineData("ImmutableSortedSet<int> c", "c.Max")]
    [InlineData("ImmutableSortedSet<int> c", "c.TryGetValue(1, out var v)")]
    [InlineData("ImmutableSortedDictionary<int, int> c", "c.ContainsKey(1)")]
    [InlineData("ImmutableSortedDictionary<int, int> c", "c.SetItem(1, 1)")]
    [InlineData("ImmutableSortedDictionary<int, int> c", "c.TryGetValue(1, out var v)")]
    public async Task AMemberThatComparesKeys_OfACollectionThatCameIn_NeedsItsComparer(string parameter, string use)
    {
        AssertRejected(await RunAsync($$"""public static void M({{parameter}}) { var r = {{use}}; }"""), NeedsDefault);
    }

    [Theory]
    [InlineData("ImmutableHashSet<int> c", "c.Count")]
    [InlineData("ImmutableHashSet<int> c", "c.IsEmpty")]
    [InlineData("ImmutableHashSet<int> c", "c.Clear()")]
    [InlineData("ImmutableDictionary<int, int> c", "c.Count")]
    [InlineData("ImmutableDictionary<int, int> c", "c.Clear().IsEmpty")]
    [InlineData("ImmutableSortedSet<int> c", "c.IsEmpty")]
    [InlineData("ImmutableSortedDictionary<int, int> c", "c.Count")]
    public async Task AMemberThatComparesNothing_NeedsNoComparer(string parameter, string use)
    {
        AssertProved(await RunAsync($$"""public static void M({{parameter}}) { var r = {{use}}; }"""));
    }

    [Fact]
    public async Task ACollectionBuiltHere_UsesTheDefaultComparer_ThroughRecordsTuplesWithAndGenerics()
    {
        AssertProved(await RunAsync("""
            public static bool Local(int x)
            {
                Spec.Requires(x < 1000, "small");
                Spec.Ensures<bool>(r => r, "built here from Empty");
                var s = ImmutableHashSet<int>.Empty.Add(x).Remove(x + 1);
                var d = ImmutableDictionary.Create<int, int>().SetItem(x, 2);
                var o = ImmutableSortedSet<int>.Empty.Add(x).Add(x);
                return s.Contains(x) && d[x] == 2 && o.Min == x && o.Clear().Add(1).Contains(1);
            }

            public static bool Through(int x)
            {
                Spec.Ensures<bool>(r => r, "a record, a with copy, a tuple and a generic identity keep the value");
                var b = new Box(ImmutableHashSet<int>.Empty.Add(x), 1);
                var c = b with { Tag = 2 };
                var t = (c.Items, 3);
                return Id(t.Items).Contains(x);
            }

            private static U Id<U>(U u) => u;

            public static bool Nested()
            {
                Spec.Ensures<bool>(r => r, "a set held in a dictionary built here");
                var d = ImmutableDictionary<int, ImmutableHashSet<int>>.Empty.Add(1, ImmutableHashSet<int>.Empty.Add(7));
                return d[1].Contains(7);
            }
            """, "[Verifiable] public sealed record Box(ImmutableHashSet<int> Items, int Tag);"));
    }

    [Fact]
    public async Task AFieldOfARecordThatCameIn_NeedsItsComparer_UnlessAContractOrAnInvariantStatesIt()
    {
        const string records = """
            [Verifiable] public sealed record Box(ImmutableHashSet<int> Items, int Tag);
            [Verifiable] public sealed record Checked(ImmutableDictionary<int, int> Map)
            {
                [Invariant("The map uses the default comparers.")]
                public bool DefaultComparers() => Map.KeyComparer == EqualityComparer<int>.Default && Map.ValueComparer == EqualityComparer<int>.Default;
            }
            """;
        AssertRejected(await RunAsync("""
            public static bool F(Box b) => b.Items.Contains(1);
            """, records), NeedsDefault);
        AssertProved(await RunAsync("""
            public static bool F(Box b)
            {
                Spec.Requires(b.Items.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Ensures<bool>(r => r, "an added member");
                return b.Items.Add(9).Contains(9);
            }

            public static bool G(Checked c)
            {
                Spec.Ensures<bool>(r => r, "the invariant states the comparers");
                return c.Map.SetItem(1, 2)[1] == 2;
            }

            public static Checked Make() => new Checked(ImmutableDictionary<int, int>.Empty.Add(1, 1));
            """, records));
    }

    // A callee the prover cannot expand (here, more than one statement) is known by its contract only. One it expands (a single
    // return) gives its value, comparer and all.
    [Fact]
    public async Task TheResultOfACall_HasTheComparerItsPostconditionStates()
    {
        const string callees = """
            public static ImmutableHashSet<int> Stated(int x)
            {
                Spec.Ensures<ImmutableHashSet<int>>(r => r.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Ensures<ImmutableHashSet<int>>(r => r.Contains(x), "holds x");
                var s = ImmutableHashSet<int>.Empty;
                return s.Add(x);
            }

            public static ImmutableHashSet<int> Unstated(int x)
            {
                Spec.Ensures<ImmutableHashSet<int>>(r => r.Contains(x), "holds x");
                var s = ImmutableHashSet<int>.Empty;
                return s.Add(x);
            }

            public static ImmutableHashSet<int> Expanded(int x) => ImmutableHashSet<int>.Empty.Add(x);
            """;
        AssertProved(await RunAsync(callees + """
            public static bool F(int x)
            {
                Spec.Ensures<bool>(r => r, "still holds x");
                return Stated(x).Add(1).Contains(x) && Expanded(x).Contains(x);
            }
            """));
        AssertRejected(await RunAsync(callees + """
            public static bool F(int x) => Unstated(x).Add(1).Contains(x);
            """), NeedsDefault);
    }

    private const string Library = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Verifiable.Contracts;

        namespace Shared;

        [Verifiable]
        public static class Sets
        {
            public static ImmutableHashSet<int> Stated(ImmutableHashSet<int> s)
            {
                Spec.Requires(s.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Ensures<ImmutableHashSet<int>>(r => r.KeyComparer == EqualityComparer<int>.Default, "the default comparer");
                Spec.Ensures<ImmutableHashSet<int>>(r => r.Count == s.Count, "the same size");
                var t = s;
                return t;
            }

            public static ImmutableHashSet<int> Unstated(ImmutableHashSet<int> s)
            {
                Spec.Ensures<ImmutableHashSet<int>>(r => r.Count == s.Count, "the same size");
                var t = s;
                return t;
            }
        }
        """;

    private static MetadataReference? _library;

    [Fact]
    public async Task TheResultOfACallIntoAnotherAssembly_HasTheComparerItsPostconditionStates()
    {
        _library ??= AnalyzerTestHarness.CompileLibraryReference(Library, "ComparerLib");
        static string Caller(string body) => $$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using Shared;
            using Verifiable.Contracts;

            namespace App;

            [Verifiable]
            public static class Caller
            {
            {{body}}
            }
            """;
        static async Task<Diagnostic[]> Run(string body) =>
            (await AnalyzerTestHarness.AnalyzeWithReferencesAsync(Caller(body), [_library!], buildProperties: null, extraGenerators: null,
                new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer()).ConfigureAwait(false)).ToArray();

        AssertProved(await Run("""
                public static bool F(int x)
                {
                    Spec.Ensures<bool>(r => r, "holds x");
                    return Sets.Stated(ImmutableHashSet<int>.Empty).Add(x).Contains(x);
                }
            """));
        AssertRejected(await Run("""
                public static bool F(int x)
                {
                    Spec.Ensures<bool>(r => r, "holds x");
                    return Sets.Unstated(ImmutableHashSet<int>.Empty).Add(x).Contains(x);
                }
            """), NeedsDefault);
    }

    [Fact]
    public async Task APostconditionThatComparesKeys_MustKnowTheComparer()
    {
        AssertRejected(await RunAsync("""
            public static ImmutableHashSet<int> F(ImmutableHashSet<int> s)
            {
                Spec.Ensures<ImmutableHashSet<int>>(r => r.Count == s.Count, "the same set");
                Spec.Ensures<ImmutableHashSet<int>>(r => !r.Contains(3) || s.Contains(3), "nothing new");
                return s;
            }
            """), NeedsDefault);
    }

    [Fact]
    public async Task ACheckInCode_ProvesTheComparer()
    {
        AssertProved(await RunAsync("""
            public static bool F(ImmutableHashSet<int> s, int x)
            {
                Spec.Ensures<bool>(r => r, "an added member, or a set with another comparer");
                if (s.KeyComparer != EqualityComparer<int>.Default) return true;
                return s.Add(x).Contains(x);
            }
            """));
    }

    [Fact]
    public async Task TheKeyComparer_DoesNotGiveTheValueComparer()
    {
        AssertProved(await RunAsync("""
            public static int F(ImmutableDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "the default key comparer");
                Spec.Requires(d.ContainsKey(1), "has 1");
                Spec.Ensures<int>(r => r == d[1], "the value");
                return d.Remove(2).Add(2, 7)[1];
            }
            """));
        AssertRejected(await RunAsync("""
            public static int F(ImmutableDictionary<int, int> d)
            {
                Spec.Requires(d.KeyComparer == EqualityComparer<int>.Default, "the default key comparer");
                Spec.Ensures<int>(r => r == 3, "Wrong: a value comparer that finds 3 equal to the old value keeps it");
                return d.SetItem(1, 3)[1];
            }
            """), "ValueComparer");
    }

    [Fact]
    public async Task OnlyTheComparerOfTheKind_IsModelled()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<int> s) => s.KeyComparer == (object)Comparer<int>.Default;
            """), "VER006");
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<int> s) => s.KeyComparer.Equals(EqualityComparer<int>.Default);
            """), "VER006");
    }

    [Fact]
    public async Task TheComparerOfANullCollection_Throws()
    {
        AssertRejected(await RunAsync("""
            public static bool F(ImmutableHashSet<int>? s) => s!.KeyComparer == EqualityComparer<int>.Default;
            """), "non-null");
    }

    [Fact]
    public async Task SetItem_KeepsAnEqualOldValue()
    {
        // EqualityComparer<double>.Default finds -0.0 equal to 0.0, so SetItem keeps 0.0 and the dictionary as it was.
        AssertProved(await RunAsync("""
            public static double F()
            {
                Spec.Ensures<double>(r => r > 0, "1 / +0.0");
                var d = ImmutableDictionary<int, double>.Empty.SetItem(1, 0.0).SetItem(1, -0.0);
                return 1.0 / d[1];
            }
            """));
        AssertRejected(await RunAsync("""
            public static double F()
            {
                Spec.Ensures<double>(r => r < 0, "Wrong: the old 0.0 stays");
                var d = ImmutableSortedDictionary<int, double>.Empty.SetItem(1, 0.0).SetItem(1, -0.0);
                return 1.0 / d[1];
            }
            """), "Wrong");
        AssertRejected(await RunAsync("""
            public static double F()
            {
                Spec.Ensures<double>(r => r < 0, "Wrong: the old 0.0 stays");
                var d = ImmutableDictionary<int, double>.Empty.SetItem(1, 0.0).SetItems(ImmutableDictionary<int, double>.Empty.Add(1, -0.0));
                return 1.0 / d[1];
            }
            """), "Wrong");
    }

    [Fact]
    public async Task Clear_ReturnsAnEmptySetItself()
    {
        // A hash set whose last item was removed is empty but not Empty, and Clear returns it as it is.
        AssertRejected(await RunAsync("""
            public static bool F()
            {
                Spec.Ensures<bool>(r => r, "Wrong: the set is not Empty");
                var s = ImmutableHashSet<int>.Empty.Add(1).Remove(1);
                return new Holder(s.Clear()) == new Holder(ImmutableHashSet<int>.Empty);
            }
            """, "[Verifiable] public sealed record Holder(ImmutableHashSet<int> Set);"), "Wrong");
        AssertProved(await RunAsync("""
            public static bool F()
            {
                Spec.Ensures<bool>(r => r, "a non-empty set with the default comparer clears to Empty");
                var s = ImmutableHashSet<int>.Empty.Add(1).Add(2);
                return new Holder(s.Clear()) == new Holder(ImmutableHashSet<int>.Empty);
            }
            """, "[Verifiable] public sealed record Holder(ImmutableHashSet<int> Set);"));
    }
}
