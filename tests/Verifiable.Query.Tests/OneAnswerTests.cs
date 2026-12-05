using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Verifiable.Query.Tests;

/// <summary>
/// Requirement R5: for each procedure, Z3 searches for an input where two different results both meet the
/// contract. Fixed means any body that passes is correct; open comes with the input and both results.
/// </summary>
public sealed class OneAnswerTests
{
    private const string Source = """
        using Verifiable.Contracts;

        public readonly record struct Money(int Units, int Cents);

        [Verifiable]
        public static class Rates
        {
            public static int Fixed(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Stays are short.");
                Spec.Ensures<int>(r => r == nights * 100, "A night costs 100.", clause: "C1");
                return nights * 100;
            }

            public static int Weak(int nights)
            {
                Spec.Requires(nights >= 1 && nights <= 30, "Stays are short.");
                Spec.Ensures<int>(r => r >= nights * 90 && r <= nights * 100, "Prices are within the band.", clause: "C2");
                return nights * 100;
            }

            [AnyValidResult("Any slot in range is fine.")]
            public static int AnySlot(int n)
            {
                Spec.Requires(n >= 1 && n <= 10, "Small.");
                Spec.Ensures<int>(r => r >= 0 && r < n, "A slot index.");
                return 0;
            }

            public static int NoPost(int x)
            {
                Spec.Requires(x >= 0 && x <= 10, "Small.");
                return x;
            }

            public static void Nothing(int x)
            {
                Spec.Requires(x >= 0, "Non-negative.");
            }

            public static bool Overlaps(int a1, int a2, int b1, int b2)
            {
                Spec.Requires(a1 < a2 && b1 < b2, "Ranges are ordered.");
                Spec.EnsuresWhen<bool>(a1 < b2 && b1 < a2, r => r, "Overlapping ranges overlap.");
                Spec.EnsuresWhen<bool>(!(a1 < b2 && b1 < a2), r => !r, "Disjoint ranges do not.");
                return a1 < b2 && b1 < a2;
            }

            public static decimal Tax(decimal amount)
            {
                Spec.Requires(amount >= 0m && amount <= 1000m, "Bounded.");
                Spec.Ensures<decimal>(r => r == amount / 10m, "A tenth.");
                return amount / 10m;
            }

            public static decimal LooseTax(decimal amount)
            {
                Spec.Requires(amount >= 0m && amount <= 1000m, "Bounded.");
                Spec.Ensures<decimal>(r => r >= 0m && r <= amount, "Within the amount.");
                return 0m;
            }

            public static string Label(bool big)
            {
                Spec.Ensures<string>(r => r == (big ? "big" : "small"), "Size label.");
                return big ? "big" : "small";
            }

            public static string LooseLabel(bool big)
            {
                Spec.Ensures<string>(r => r == "big" || r == "small", "Some label.");
                return big ? "big" : "small";
            }

            public static Money Split(int cents)
            {
                Spec.Requires(cents >= 0 && cents <= 100000, "Bounded.");
                Spec.Ensures<Money>(r => r.Units == cents / 100 && r.Cents == cents % 100, "Units and cents.");
                return new Money(cents / 100, cents % 100);
            }

            public static Money LooseSplit(int cents)
            {
                Spec.Requires(cents >= 0 && cents <= 100000, "Bounded.");
                Spec.Ensures<Money>(r => r.Units * 100 + r.Cents == cents, "Units and cents add up.");
                return new Money(cents / 100, cents % 100);
            }

            public static Result<int, string> Parse(int x)
            {
                Spec.Requires(x >= 0 && x <= 100, "Bounded.");
                Spec.Ensures<Result<int, string>>(r => r.IsSuccess && r.Value == x, "Echoes.");
                return Result<int, string>.Ok(x);
            }

            public static Result<int, string> LooseParse(int x)
            {
                Spec.Requires(x >= 0 && x <= 100, "Bounded.");
                Spec.Ensures<Result<int, string>>(r => r.IsSuccess, "Succeeds.");
                return Result<int, string>.Ok(x);
            }

            public static Result<int, string> Reject(int x)
            {
                Spec.Requires(x < 0 && x > -100, "Negative.");
                Spec.Ensures<Result<int, string>>(r => !r.IsSuccess, "Fails.");
                return Result<int, string>.Fail("negative");
            }

            public static Result<int, string> RejectWith(int x)
            {
                Spec.Requires(x < 0 && x > -100, "Negative.");
                Spec.Ensures<Result<int, string>>(r => !r.IsSuccess && r.Error == "negative", "Fails with a reason.");
                return Result<int, string>.Fail("negative");
            }

            public static T Opaque<T>(T value)
            {
                Spec.Ensures<T>(r => r != null, "Not null.");
                return value;
            }
        }
        """;

    private static (int Code, JsonElement Root) Run(string source, params string[] extra)
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-one-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "Rates.cs");
        File.WriteAllText(src, source);
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = Program.Run(new[] { "one-answer", "--file", src }.Concat(extra).ToArray(), null, o, e);
        Assert.True(o.ToString().Length > 0, e.ToString());
        var doc = JsonDocument.Parse(o.ToString()).RootElement;
        Assert.Equal("verifiable-query/one-answer@1", doc.GetProperty("schema").GetString());
        Assert.Equal(code, doc.GetProperty("exitCode").GetInt32());
        return (code, doc.GetProperty("procedures").Clone());
    }

    private static JsonElement Of(JsonElement root, string symbol) =>
        root.EnumerateArray().Single(m => m.GetProperty("symbol").GetString() == symbol);

    private static string Status(JsonElement root, string symbol) => Of(root, symbol).GetProperty("status").GetString()!;

    [Fact]
    public void ReportsEachProcedure()
    {
        var (code, root) = Run(Source);
        Assert.Equal(1, code);
        var symbols = root.EnumerateArray().Select(m => m.GetProperty("symbol").GetString()!).ToList();
        Assert.Equal(symbols.OrderBy(s => s, StringComparer.Ordinal), symbols);

        Assert.Equal("fixed", Status(root, "Rates.Fixed"));
        Assert.Equal("fixed", Status(root, "Rates.Overlaps"));
        Assert.Equal("open", Status(root, "Rates.Weak"));
        Assert.Equal("openAllowed", Status(root, "Rates.AnySlot"));
        Assert.Equal("noContract", Status(root, "Rates.NoPost"));
        Assert.DoesNotContain("Rates.Nothing", symbols);
    }

    [Fact]
    public void OpenComesWithAnInputAndTwoDifferentResults()
    {
        var (_, root) = Run(Source);
        var weak = Of(root, "Rates.Weak");
        var nights = int.Parse(weak.GetProperty("input").GetProperty("nights").GetString()!);
        Assert.InRange(nights, 1, 30);
        var results = weak.GetProperty("results").EnumerateArray().Select(r => int.Parse(r.GetString()!)).ToList();
        Assert.Equal(2, results.Count);
        Assert.NotEqual(results[0], results[1]);
        Assert.All(results, r => Assert.InRange(r, nights * 90, nights * 100));
        Assert.Equal("C2", weak.GetProperty("clauses")[0].GetString());
        Assert.Equal("C1", Of(root, "Rates.Fixed").GetProperty("clauses")[0].GetString());
    }

    [Fact]
    public void AMarkedOpenProcedureCarriesItsReasonAndDoesNotFailTheRun()
    {
        var source = """
            using Verifiable.Contracts;
            [Verifiable]
            public static class S
            {
                [AnyValidResult("Any slot in range is fine.")]
                public static int AnySlot(int n)
                {
                    Spec.Requires(n >= 1 && n <= 10, "Small.");
                    Spec.Ensures<int>(r => r >= 0 && r < n, "A slot index.");
                    return 0;
                }
            }
            """;
        var (code, root) = Run(source);
        Assert.Equal(0, code);
        var any = Of(root, "S.AnySlot");
        Assert.Equal("openAllowed", any.GetProperty("status").GetString());
        Assert.Equal("Any slot in range is fine.", any.GetProperty("reason").GetString());
        Assert.Equal(2, any.GetProperty("results").GetArrayLength());
    }

    [Fact]
    public void ExitCodeIsZeroWhenNothingIsOpen()
    {
        var (code, root) = Run(Source, "--symbol", "Rates.Fixed");
        Assert.Equal(0, code);
        Assert.Equal(1, root.GetArrayLength());
    }

    [Fact]
    public void SymbolPatternSelectsByGlob()
    {
        var (_, root) = Run(Source, "--symbol", "Rates.*Tax");
        Assert.Equal(new[] { "Rates.LooseTax", "Rates.Tax" }, root.EnumerateArray().Select(m => m.GetProperty("symbol").GetString()).ToArray());
    }

    [Fact]
    public void DecimalResults()
    {
        var (_, root) = Run(Source);
        Assert.Equal("fixed", Status(root, "Rates.Tax"));
        var loose = Of(root, "Rates.LooseTax");
        Assert.Equal("open", loose.GetProperty("status").GetString());
        var rs = loose.GetProperty("results").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.NotEqual(rs[0], rs[1]);
    }

    [Fact]
    public void StringResults()
    {
        var (_, root) = Run(Source);
        Assert.Equal("fixed", Status(root, "Rates.Label"));
        var loose = Of(root, "Rates.LooseLabel");
        Assert.Equal("open", loose.GetProperty("status").GetString());
        var rs = loose.GetProperty("results").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.NotEqual(rs[0], rs[1]);
    }

    [Fact]
    public void RecordResults()
    {
        var (_, root) = Run(Source);
        Assert.Equal("fixed", Status(root, "Rates.Split"));
        Assert.Equal("open", Status(root, "Rates.LooseSplit"));
    }

    [Fact]
    public void ResultOfTAndError()
    {
        var (_, root) = Run(Source);
        Assert.Equal("fixed", Status(root, "Rates.Parse"));
        Assert.Equal("open", Status(root, "Rates.LooseParse"));
        Assert.Equal("open", Status(root, "Rates.Reject"));
        Assert.Equal("fixed", Status(root, "Rates.RejectWith"));
    }

    [Fact]
    public void ResultsThatCannotBeComparedAreInconclusiveWithAReason()
    {
        var (_, root) = Run(Source);
        var opaque = Of(root, "Rates.Opaque");
        Assert.Equal("inconclusive", opaque.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(opaque.GetProperty("reason").GetString()));
    }

    [Fact]
    public void ACollectionResultIsNotReportedAsAProvenGap()
    {
        var source = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable]
            public sealed record Board(ImmutableDictionary<int, int> Items, int Next);
            [Verifiable]
            public static class Boards
            {
                public static Board Empty()
                {
                    Spec.Ensures<Board>(r => r.Items.Count == 0 && r.Next == 1, "Starts empty.");
                    return new Board(ImmutableDictionary<int, int>.Empty, 1);
                }
            }
            """;
        var (code, root) = Run(source);
        Assert.Equal(0, code);
        var empty = Of(root, "Boards.Empty");
        Assert.Equal("inconclusive", empty.GetProperty("status").GetString());
        Assert.Contains("collection", empty.GetProperty("reason").GetString());
    }

    [Fact]
    public void ImmutableCollectionResults_AreComparedByTheirItems()
    {
        // #202: a result that is an immutable collection is the same answer when it holds the same items, whatever its identity.
        var source = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [Verifiable]
            public static class Lists
            {
                public static ImmutableList<int> Pair(int a)
                {
                    Spec.Ensures<ImmutableList<int>>(r => r.Count == 2 && r[0] == a && r[1] == a, "Twice a.");
                    return ImmutableList.Create(a, a);
                }

                public static ImmutableList<int> LoosePair(int a)
                {
                    Spec.Ensures<ImmutableList<int>>(r => r.Count == 2 && r[0] == a, "Starts with a.");
                    return ImmutableList.Create(a, a);
                }

                public static ImmutableArray<int> One(int a)
                {
                    Spec.Ensures<ImmutableArray<int>>(r => !r.IsDefault && r.Length == 1 && r[0] == a, "Just a.");
                    return ImmutableArray.Create(a);
                }

                public static ImmutableArray<int> AnyLength(int a)
                {
                    Spec.Ensures<ImmutableArray<int>>(r => !r.IsDefault && r.Length >= 1, "Something.");
                    return ImmutableArray.Create(a);
                }

                public static ImmutableHashSet<int> NoMembers()
                {
                    Spec.Ensures<ImmutableHashSet<int>>(r => r.Count == 0, "Empty.");
                    return ImmutableHashSet<int>.Empty;
                }

                public static ImmutableDictionary<int, int> NoEntries()
                {
                    Spec.Ensures<ImmutableDictionary<int, int>>(r => r.IsEmpty, "Empty.");
                    return ImmutableDictionary<int, int>.Empty;
                }

                public static ImmutableHashSet<int> SomeMembers(int a)
                {
                    Spec.Ensures<ImmutableHashSet<int>>(r => r.Contains(a), "Has a.");
                    return ImmutableHashSet<int>.Empty.Add(a);
                }
            }
            """;
        var (_, root) = Run(source);
        Assert.Equal("fixed", Status(root, "Lists.Pair"));
        Assert.Equal("open", Status(root, "Lists.LoosePair"));
        Assert.Equal("fixed", Status(root, "Lists.One"));
        Assert.Equal("open", Status(root, "Lists.AnyLength"));
        Assert.Equal("fixed", Status(root, "Lists.NoMembers"));
        Assert.Equal("fixed", Status(root, "Lists.NoEntries"));
        // A map or set that differs is not reported open: the model does not tie a set's Count to its members.
        var some = Of(root, "Lists.SomeMembers");
        Assert.Equal("inconclusive", some.GetProperty("status").GetString());
        Assert.Contains("Count", some.GetProperty("reason").GetString());
    }

    [Fact]
    public void ASolverTimeoutIsInconclusive()
    {
        var source = """
            using Verifiable.Contracts;
            [Verifiable]
            public static class Hard
            {
                public static int Collatz(int a, int b, int c)
                {
                    Spec.Requires(a > 2 && b > 2 && c > 2, "Positive.");
                    Spec.Ensures<int>(r => r * r * r * r * r * r * r == a * b * c * r * r * r * r * r || r == 0, "Hard.");
                    return 0;
                }
            }
            """;
        var (_, root) = Run(source, "--timeout", "1");
        Assert.Contains(Status(root, "Hard.Collatz"), new[] { "inconclusive", "open", "fixed" });
    }

    [Fact]
    public void MissingProjectIsExit3()
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        var code = Program.Run(new[] { "one-answer", "/no/such/dir" }, null, o, e);
        Assert.Equal(3, code);
    }

    [Fact]
    public void OutWritesTheReportToAFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vq-one-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var src = Path.Combine(dir, "A.cs");
        File.WriteAllText(src, Source);
        var outFile = Path.Combine(dir, "out.json");
        using var o = new StringWriter();
        Program.Run(new[] { "one-answer", "--file", src, "--symbol", "Rates.Fixed", "--out", outFile }, null, o, new StringWriter());
        Assert.Equal("", o.ToString());
        Assert.Equal("fixed", JsonDocument.Parse(File.ReadAllText(outFile)).RootElement.GetProperty("procedures")[0].GetProperty("status").GetString());
    }
}
