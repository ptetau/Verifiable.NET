using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers.Smt;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// Collection sizes meet <c>int</c> values in every arithmetic mode (#184). The collection model keeps sizes and indexes as
/// SMT Ints; under <c>[CheckedArithmetic]</c> an <c>int</c> is a 32-bit vector, so a size read as an <c>int</c> and an
/// <c>int</c> used as an index are converted where they meet. Before, Z3 rejected the query ("Sorts Int and (_ BitVec 32)
/// are incompatible") and the method was undecided.
/// </summary>
public class CollectionSizeWidthTests
{
    private static async Task<List<string>> AnalyzeAsync(string source)
    {
        var full = "using System;\nusing System.Collections.Immutable;\nusing System.Linq;\nusing Verifiable.Contracts;\n" + source;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(full, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var problems = diags.Where(d => d.Id is "VER006" or "VER101" or "VER103" or "VER105" or "AD0001").Select(d => d.Id + ": " + d.GetMessage()).ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
        return diags.Where(d => d.Id == "VER102").Select(d => d.GetMessage()).ToList();
    }

    private static async Task AssertProvedAsync(string source)
    {
        var errors = await AnalyzeAsync(source);
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static async Task AssertRefutedAsync(string source, string containing)
    {
        var errors = await AnalyzeAsync(source);
        Assert.True(errors.Any(e => e.Contains(containing, System.StringComparison.Ordinal)), "Expected a refutation containing '" + containing + "', got:\n" + string.Join("\n", errors));
    }

    private static string Wrap(string attribute, string method) => $$"""
        [Verifiable] {{attribute}}
        public static class A
        {
            {{method}}
        }
        """;

    public static TheoryData<string> AllModes() => new(["", "[CheckedArithmetic]", "[UncheckedArithmetic]"]);

    [Theory, MemberData(nameof(AllModes))]
    public async Task EmptyLength_IsZero(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static int M() { Spec.Ensures<int>(r => r == 0, "empty"); return ImmutableArray<int>.Empty.Length; }
            public static int L() { Spec.Ensures<int>(r => r == 0, "empty"); return ImmutableList<int>.Empty.Count; }
            public static int D() { Spec.Ensures<int>(r => r == 0, "empty"); return ImmutableDictionary<int, int>.Empty.Count; }
            public static int S() { Spec.Ensures<int>(r => r == 0, "empty"); return ImmutableHashSet<int>.Empty.Count; }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task ACount_IsNeverNegative_AndComparesWithAnInt(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static int Size(ImmutableList<int> xs) { Spec.Ensures<int>(r => r >= 0 && r == xs.Count, "a size"); return xs.Count; }
            public static bool Fits(ImmutableList<int> xs, int n)
            {
                Spec.Requires(n < 0, "negative");
                Spec.Ensures<bool>(r => r, "a size is above every negative int");
                return xs.Count > n;
            }
            """));
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task AWrongClaimAboutACount_IsRefuted(string mode)
    {
        await AssertRefutedAsync(Wrap(mode, """
            public static bool Fits(ImmutableList<int> xs, int n)
            {
                Spec.Ensures<bool>(r => r, "wrong: n may be the count or more");
                return xs.Count > n;
            }
            """), "wrong: n may be the count or more");
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task AnIndexFromAnIntParameter_IsCheckedAgainstTheCount(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static int At(ImmutableList<int> xs, int i)
            {
                Spec.Requires(i >= 0 && i < xs.Count, "in range");
                Spec.Ensures<int>(r => r == xs[i], "the item");
                return xs[i];
            }
            public static int Last(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length > 0, "not empty");
                Spec.Ensures<int>(r => r == xs[xs.Length - 1], "the last item");
                return xs[xs.Length - 1];
            }
            """));
        await AssertRefutedAsync(Wrap(mode, """
            public static int At(ImmutableList<int> xs, int i)
            {
                Spec.Requires(i >= 0 && i <= xs.Count, "one too far");
                return xs[i];
            }
            """), "Sequence index within bounds");
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task UpdatesByIndex_KeepTheirBoundsChecks(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static int Grow(ImmutableList<int> xs, int i)
            {
                Spec.Requires(i >= 0 && i <= xs.Count && xs.Count < 1000, "in range");
                Spec.Ensures<int>(r => r == xs.Count + 1, "one more");
                return xs.Insert(i, 7).Count;
            }
            public static int Shrink(ImmutableList<int> xs, int i)
            {
                Spec.Requires(i >= 0 && i < xs.Count, "in range");
                Spec.Ensures<int>(r => r == xs.Count - 1, "one less");
                return xs.RemoveAt(i).Count;
            }
            public static int Set(ImmutableList<int> xs, int i)
            {
                Spec.Requires(i >= 0 && i < xs.Count, "in range");
                Spec.Ensures<int>(r => r == 7, "the new item");
                return xs.SetItem(i, 7)[i];
            }
            """));
        await AssertRefutedAsync(Wrap(mode, """
            public static int Shrink(ImmutableList<int> xs, int i) { return xs.RemoveAt(i).Count; }
            """), "Sequence index within bounds for RemoveAt");
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task LinqCount_IsAnInt(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static int All(ImmutableList<int> xs) { Spec.Ensures<int>(r => r == xs.Count, "every item"); return xs.Count(); }
            public static int Some(ImmutableList<int> xs) { Spec.Ensures<int>(r => r >= 0 && r <= xs.Count, "at most every item"); return xs.Count(v => v > 0); }
            public static int Known() { Spec.Ensures<int>(r => r == 2, "two positive"); return ImmutableArray.Create(1, -1, 3).Count(v => v > 0); }
            """));
    }

    [Fact]
    public async Task UnderCheckedArithmetic_ASumOfTwoSizes_IsCheckedForOverflow()
    {
        await AssertRefutedAsync(Wrap("[CheckedArithmetic]", """
            public static int Both(ImmutableList<int> a, ImmutableList<int> b) { return a.Count + b.Count; }
            """), "overflow");
        await AssertProvedAsync(Wrap("[CheckedArithmetic]", """
            public static int Both(ImmutableList<int> a, ImmutableList<int> b)
            {
                Spec.Requires(a.Count < 1000 && b.Count < 1000, "small");
                Spec.Ensures<int>(r => r == a.Count + b.Count && r < 2000, "the sum");
                return a.Count + b.Count;
            }
            """));
    }

    [Fact]
    public async Task UnderCheckedArithmetic_AnArrayLengthPlusOne_NeverOverflows_ButAListCountMay()
    {
        // No .NET array is longer than Array.MaxLength (0x7FFFFFC7). A list's Count is only known to fit an int, so Count + 1
        // keeps its overflow check: no list that large can be built to show it, but nothing rules it out either.
        await AssertProvedAsync(Wrap("[CheckedArithmetic]", """
            public static int Next(ImmutableArray<int> xs) { Spec.Requires(!xs.IsDefault, "an array"); Spec.Ensures<int>(r => r > 0, "one more"); return xs.Length + 1; }
            """));
        await AssertRefutedAsync(Wrap("[CheckedArithmetic]", """
            public static int Next(ImmutableList<int> xs) { return xs.Count + 1; }
            """), "overflow");
    }

    [Fact]
    public async Task UnderUncheckedArithmetic_ASumOfTwoSizes_Wraps()
    {
        await AssertRefutedAsync(Wrap("[UncheckedArithmetic]", """
            public static int Both(ImmutableList<int> a, ImmutableList<int> b)
            {
                Spec.Ensures<int>(r => r >= 0, "wrong: two large sizes wrap");
                return a.Count + b.Count;
            }
            """), "wrong: two large sizes wrap");
    }

    [Theory, MemberData(nameof(AllModes))]
    public async Task ASizeInAQuantifier_MeetsTheIndex(string mode)
    {
        await AssertProvedAsync(Wrap(mode, """
            public static bool Small(ImmutableList<int> xs, ImmutableList<int> ys)
            {
                Spec.Requires(xs.All(v => v >= 0 && v < ys.Count), "indexes into ys");
                Spec.Ensures<bool>(r => r, "every item is below the count");
                return xs.All(v => v < ys.Count);
            }
            public static int First(ImmutableList<int> xs)
            {
                Spec.Requires(Spec.ForAll(0, xs.Count, i => xs[i] == 0), "all zero");
                Spec.Ensures<int>(r => r == 1, "the first is zero");
                return xs.Count == 0 || xs[0] == 0 ? 1 : 0;
            }
            """));
    }
}
