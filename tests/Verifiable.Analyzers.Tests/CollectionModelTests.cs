using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The collection model says what .NET does (#152): a reference left at its default is null, a possibly-null LINQ
/// source throws, an <c>IReadOnlyList&lt;T&gt;</c> may be any implementation, keys are compared as the default comparer
/// compares them, and <c>ImmutableList.Create</c> with an array that is not written out is not followed.
/// </summary>
public class CollectionModelTests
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

            public struct ListHolder { public ImmutableList<int> Items; }
            public struct MaybeListHolder { public ImmutableList<int>? Items; }
            public struct ArrayHolder { public ImmutableArray<int> Items; }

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
        Assert.False(d.Any(x => x.Severity == DiagnosticSeverity.Error || x.Id is "VER101" or "VER106"), Show(d));

    private static void AssertRejected(Diagnostic[] d, string messagePart) =>
        Assert.True(d.Any(x => x.Severity == DiagnosticSeverity.Error && x.GetMessage().Contains(messagePart)), Show(d));

    [Fact]
    public async Task DefaultStruct_WithAListField_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public static int F()
            {
                Spec.Ensures<int>(r => r == 0, "Empty.");
                var h = default(ListHolder);
                return h.Items.Count;
            }
            """), "leaves 'ListHolder.Items' null");
    }

    [Fact]
    public async Task DefaultStruct_WithANullableListField_HoldsNull()
    {
        AssertProved(await RunAsync("""
            public static bool F()
            {
                Spec.Ensures<bool>(r => r, "A default holder has no list.");
                var h = default(MaybeListHolder);
                return h.Items is null;
            }
            """));
    }

    [Fact]
    public async Task DefaultStruct_WithAnArrayField_IsDefault()
    {
        AssertProved(await RunAsync("""
            public static bool F()
            {
                Spec.Ensures<bool>(r => r, "A default holder has a default array.");
                var h = default(ArrayHolder);
                return h.Items.IsDefault;
            }
            """));
    }

    [Fact]
    public async Task ObjectInitializer_ThatSetsTheList_IsProved()
    {
        AssertProved(await RunAsync("""
            public static int F()
            {
                Spec.Ensures<int>(r => r == 0, "Empty.");
                var h = new ListHolder { Items = ImmutableList<int>.Empty };
                return h.Items.Count;
            }
            """));
    }

    [Fact]
    public async Task Linq_OnAPossiblyNullSource_IsRefused_AndProvedOnceChecked()
    {
        // The source is an argument for Count's non-nullable parameter, so the goal of #268 reports it.
        AssertRejected(await RunAsync("""
            public static int F(ImmutableList<int>? xs)
            {
                Spec.Ensures<int>(r => r >= 0, "A count.");
                return xs!.Count(x => x > 0);
            }
            """), "Pass a value that is not null on every path");

        AssertProved(await RunAsync("""
            public static int F(ImmutableList<int>? xs)
            {
                Spec.Ensures<int>(r => r >= 0, "A count.");
                if (xs is null) return 0;
                return xs.Count(x => x > 0);
            }
            """));
    }

    [Theory]
    [InlineData("IReadOnlyList<int>", "xs.Count")]
    [InlineData("IReadOnlyList<int>", "xs[0]")]
    [InlineData("IReadOnlyList<int>", "xs.Count(x => x > 0)")]
    [InlineData("IImmutableList<int>", "xs.Count")]
    [InlineData("IImmutableList<int>", "xs.Add(1).Count")]
    [InlineData("IImmutableList<int>", "((ImmutableList<int>)xs).Count")]
    public async Task OpenSequenceInterface_IsNotModelled(string type, string read)
    {
        AssertRejected(await RunAsync($$"""
            public static int F({{type}} xs)
            {
                Spec.Ensures<int>(r => r == r, "Anything.");
                return {{read}};
            }
            """), read.StartsWith("((", StringComparison.Ordinal)
                // A cast down from the interface is refused before anything reads the list: it tests the runtime type.
                ? "depends on the runtime type"
                : "may be any implementation");
    }

    [Fact]
    public async Task ImmutableList_SeenThroughIReadOnlyList_KeepsItsModel()
    {
        AssertProved(await RunAsync("""
            public static int F(int x)
            {
                Spec.Ensures<int>(r => r == 2, "Two items.");
                IReadOnlyList<int> xs = ImmutableList.Create(x, x);
                return xs.Count(v => v == x);
            }
            """));
    }

    [Fact]
    public async Task Branches_ThatMixAKnownListAndAnOpenOne_AreOpen()
    {
        AssertRejected(await RunAsync("""
            public static int F(IReadOnlyList<int> other, bool pick)
            {
                Spec.Ensures<int>(r => r >= 0, "A count.");
                IReadOnlyList<int> xs = ImmutableList.Create(1);
                if (pick) xs = other;
                return xs.Count;
            }
            """), "may be any implementation");
    }

    [Fact]
    public async Task GroupBy_OnDateTimeOffset_ComparesInstants()
    {
        AssertProved(await RunAsync("""
            public static bool F(DateTimeOffset a, DateTimeOffset b)
            {
                Spec.Requires(a == b, "One instant.");
                Spec.Ensures<bool>(r => r, "One group.");
                return ImmutableList.Create(a, b).GroupBy(x => x).Any(g => g.Count() > 1);
            }
            """));

        AssertRejected(await RunAsync("""
            public static bool F(DateTimeOffset a, DateTimeOffset b)
            {
                Spec.Requires(a == b && a.Offset != b.Offset, "One instant, two offsets.");
                Spec.Ensures<bool>(r => r, "Two groups.");
                return ImmutableList.Create(a, b).GroupBy(x => x).All(g => g.Count() == 1);
            }
            """), "Two groups");
    }

    [Theory]
    [InlineData("ImmutableArray<int>")]
    [InlineData("ImmutableList<int>")]
    public async Task GroupBy_OnACollectionKey_IsRefused(string keyType)
    {
        AssertRejected(await RunAsync($$"""
            public static bool F(ImmutableList<{{keyType}}> xs)
            {
                Spec.Ensures<bool>(r => r || !r, "Answers.");
                return xs.GroupBy(k => k).Any(g => g.Count() > 1);
            }
            """), "compared by reference");
    }

    [Theory]
    [InlineData("ImmutableDictionary<DateTimeOffset, int>.Empty.SetItem(a, 1).Count")]
    [InlineData("ImmutableHashSet<DateTimeOffset>.Empty.Add(a).Count")]
    [InlineData("ImmutableDictionary<ImmutableArray<int>, int>.Empty.SetItem(ImmutableArray.Create(1), 1).Count")]
    public async Task MapKeys_ThatTheModelCannotCompare_AreRefused(string expr)
    {
        AssertRejected(await RunAsync($$"""
            public static int F(DateTimeOffset a)
            {
                Spec.Ensures<int>(r => r == 1, "One key.");
                return {{expr}};
            }
            """), "is not modelled");
    }

    [Fact]
    public async Task ACustomComparer_IsRefused()
    {
        AssertRejected(await RunAsync("""
            public static int F(IEqualityComparer<string> cmp)
            {
                Spec.Ensures<int>(r => r == 2, "Two keys.");
                return ImmutableDictionary.Create<string, int>(cmp).SetItem("a", 1).SetItem("A", 2).Count;
            }
            """), "takes a comparer");
    }

    [Theory]
    [InlineData("ImmutableList.Create<int>((int[])null!)")]
    [InlineData("ImmutableArray.Create<int>(ImmutableArray.Create(1, 2), 0, 1)")]
    public async Task Create_WithItemsNotWrittenOut_IsRefused(string create)
    {
        AssertRejected(await RunAsync($$"""
            public static int F()
            {
                Spec.Ensures<int>(r => r >= 0, "A count.");
                var xs = {{create}};
                return xs.Length;
            }
            """.Replace("xs.Length", create.StartsWith("ImmutableList") ? "xs.Count" : "xs.Length")), "is not modelled");
    }

    [Fact]
    public async Task Create_WithItemsWrittenOut_IsProved()
    {
        AssertProved(await RunAsync("""
            public static int F(int x)
            {
                Spec.Ensures<int>(r => r == 3, "Three items.");
                return ImmutableList.Create(x, x).Count + ImmutableArray.Create(x).Length;
            }
            """));
    }

    [Theory]
    [InlineData("ImmutableList<int>", "ImmutableList<int>.Empty.Add(x)", "ImmutableList<int>.Empty.Add(x)")]
    [InlineData("ImmutableList<int>", "[x]", "[x]")]
    [InlineData("ImmutableList<int>", "ImmutableList.Create(x)", "ImmutableList.Create(x)")]
    [InlineData("ImmutableDictionary<int, int>", "ImmutableDictionary<int, int>.Empty.Add(x, 1)", "ImmutableDictionary<int, int>.Empty.Add(x, 1)")]
    [InlineData("ImmutableHashSet<int>", "ImmutableHashSet<int>.Empty.Add(x)", "ImmutableHashSet<int>.Empty.Add(x)")]
    [InlineData("ImmutableHashSet<int>", "ImmutableHashSet<int>.Empty.Add(x)", "a.Add(x)")]
    public async Task ImmutableCollections_InARecord_CompareByReference(string type, string first, string second)
    {
        // A record's == compares an immutable collection field by reference (#131): two collections built apart (or one
        // that may be a new object, like a.Add(x) of an item already there) are not known to be equal.
        var d = await RunAsync($$"""
            public readonly record struct Box({{type}} Items);
            public static bool Same(int x)
            {
                Spec.Ensures<bool>(r => r);
                {{type}} a = {{first}};
                {{type}} b = {{second}};
                return new Box(a) == new Box(b);
            }
            """);
        Assert.Contains(d, x => x.Id == "VER102" && x.GetMessage().Contains("Postcondition"));
    }

    [Fact]
    public async Task ImmutableCollections_SameObject_IsEqual()
    {
        var d = await RunAsync("""
            public readonly record struct Shelf(ImmutableList<int> Items, ImmutableDictionary<int, int> Prices, ImmutableHashSet<int> Tags, int Count);
            public static bool Same(Shelf shelf, int n)
            {
                Spec.Ensures<bool>(r => r);
                var moved = shelf with { Count = n };
                return (moved with { Count = shelf.Count }) == shelf &&
                       new Shelf(ImmutableList<int>.Empty, ImmutableDictionary<int, int>.Empty, ImmutableHashSet<int>.Empty, 0) ==
                       new Shelf(ImmutableList<int>.Empty, ImmutableDictionary<int, int>.Empty, ImmutableHashSet<int>.Empty, 0);
            }
            """);
        AssertProved(d);
    }

    [Fact]
    public async Task CollectionExpression_OfAHashSet_IsRefused_NotTakenForEmpty()
    {
        // Found by the collection translation validation (#131): [x] was lowered to the set's default, so Count == 0 was provable.
        AssertRejected(await RunAsync("""
            public static bool F(int x)
            {
                Spec.Ensures<bool>(r => r, "Empty.");
                ImmutableHashSet<int> s = [x];
                return s.Count == 0;
            }
            """), "is not modelled");
        AssertProved(await RunAsync("""
            public static int F()
            {
                Spec.Ensures<int>(r => r == 0, "Empty.");
                ImmutableHashSet<int> s = [];
                return s.Count;
            }
            """));
    }
}
