using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Verifiable.Analyzers.Smt;
using Verifiable.Contracts;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary><c>Spec.Sum</c>: totals in contracts, proved with a function per term defined by unfolding instances (see docs/manual.md, Totals).</summary>
public class SpecSumTests
{
    private static async Task<List<Diagnostic>> AnalyzeAsync(string attribute, string methods)
    {
        var source = $$"""
            using System;
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;
            [Verifiable] {{attribute}}
            public static class A
            {
                {{methods}}
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "AD0001").ToList();
    }

    private static string Describe(IEnumerable<Diagnostic> diags) => string.Join("\n", diags.Select(d => d.Id + ": " + d.GetMessage()));

    private static async Task AssertProvedAsync(string attribute, string methods)
    {
        var errors = await AnalyzeAsync(attribute, methods);
        Assert.True(errors.Count == 0, Describe(errors));
    }

    private static async Task<List<string>> RefutedAsync(string attribute, string methods)
    {
        var errors = await AnalyzeAsync(attribute, methods);
        var other = errors.Where(d => d.Id != "VER102").ToList();
        Assert.True(other.Count == 0, Describe(other));
        Assert.NotEmpty(errors);
        return errors.Select(d => d.GetMessage()).ToList();
    }

    private const string LongLedger = """
        public static long Balance(ImmutableArray<long> entries)
        {
            Spec.Requires(!entries.IsDefault && entries.Length <= 1000 &&
                entries.All(e => e >= -1_000_000 && e <= 1_000_000), "Bounded ledger.");
            Spec.Ensures<long>(r => r == Spec.Sum(0, entries.Length, k => entries[k]), "The balance is the sum of the entries.");
            long total = 0;
            for (var i = 0; i < entries.Length; i++)
            {
                Spec.LoopInvariant(i >= 0 && i <= entries.Length &&
                    total >= -1_000_000L * i && total <= 1_000_000L * i &&
                    total == Spec.Sum(0, i, k => entries[k]), "total is the sum of the entries before i.");
                Spec.Decreases(entries.Length - i, "i goes up.");
                total += entries[i];
            }
            return total;
        }
        """;

    [Fact]
    public async Task PrefixSumInALoopInvariant_IsProved() => await AssertProvedAsync("", LongLedger);

    [Theory]
    [InlineData("public static long F() { Spec.Ensures<long>(r => r == Spec.Sum(0, 4, k => (long)k * k), \"0+1+4+9\"); return 14; }")]
    [InlineData("public static int F(int n) { Spec.Ensures<int>(r => r == Spec.Sum(n, n, k => k * 2), \"empty\"); return 0; }")]
    [InlineData("public static long F(int a, int b) { Spec.Requires(a >= 0 && a <= 1000 && b >= a && b <= a + 1, \"p\"); Spec.Ensures<long>(r => r == Spec.Sum(a, b, k => (long)k), \"at most one term\"); return a == b ? 0 : a; }")]
    public async Task BitVectorSums_AreProved(string method) => await AssertProvedAsync("[CheckedArithmetic]", method);

    [Fact]
    public async Task SameTypeSumInALoop_IsNotProved_WithBitVectors()
    {
        // Documented limit: under [CheckedArithmetic] the overflow check of an int sum of int terms has nothing linking
        // it to the running total, so it is not proved (sound, not complete).
        var errors = await AnalyzeAsync("[CheckedArithmetic]", """
            public static int Count(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000, "Small n.");
                Spec.Ensures<int>(r => r == Spec.Sum(0, n, k => k % 2), "How many odd numbers are below n.");
                var total = 0;
                for (var i = 0; i < n; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= n && total >= 0 && total <= i && total == Spec.Sum(0, i, k => k % 2), "Running count.");
                    Spec.Decreases(n - i, "i goes up.");
                    total += i % 2;
                }
                return total;
            }
            """);
        Assert.Contains(errors, d => d.GetMessage().Contains("Spec.Sum must fit in int", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CountingLoop_IsProved_WithBitVectors()
    {
        await AssertProvedAsync("[CheckedArithmetic]", """
            public static long Count(int n)
            {
                Spec.Requires(n >= 0 && n <= 10000, "Small n.");
                Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)(k % 2)), "How many odd numbers are below n.");
                long total = 0;
                for (var i = 0; i < n; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= n && total >= 0 && total <= i && total == Spec.Sum(0, i, k => (long)(k % 2)), "Running count.");
                    Spec.Decreases(n - i, "i goes up.");
                    total += i % 2;
                }
                return total;
            }
            """);
    }

    [Theory]
    [InlineData("public static long F() { Spec.Ensures<long>(r => r == Spec.Sum(0, 4, k => (long)k * k), \"0+1+4+9\"); return 13; }")]
    [InlineData("public static int F(int a) { Spec.Requires(a >= 0, \"p\"); Spec.Ensures<int>(r => r == Spec.Sum(0, 2, k => a), \"twice a\"); return 2 * a; }")]
    public async Task BitVectorSums_AreRefuted(string method) => await RefutedAsync("[CheckedArithmetic]", method);

    [Fact]
    public async Task IntPrefixSum_WhileLoop_IsProved()
    {
        await AssertProvedAsync("", """
            public static int Total(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 100 && xs.All(v => v >= 0 && v <= 1000), "Small items.");
                Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Length, k => xs[k]) && r >= 0, "The total.");
                var total = 0;
                var i = 0;
                while (i < xs.Length)
                {
                    Spec.LoopInvariant(i >= 0 && i <= xs.Length && total >= 0 && total <= 1000 * i && total == Spec.Sum(0, i, k => xs[k]), "Running total.");
                    Spec.Decreases(xs.Length - i, "i goes up.");
                    total = total + xs[i];
                    i = i + 1;
                }
                return total;
            }
            """);
    }

    [Theory]
    [InlineData("public static int F(int n) { Spec.Ensures<int>(r => r == Spec.Sum(n, n, k => k * 2), \"empty\"); return 0; }")]
    [InlineData("public static int F(int n) { Spec.Requires(n >= 0 && n <= 1000, \"p\"); Spec.Ensures<int>(r => r == Spec.Sum(n, 0, k => k), \"reversed is empty\"); return 0; }")]
    [InlineData("public static int F() { Spec.Ensures<int>(r => r == Spec.Sum(0, 4, k => k * k), \"0+1+4+9\"); return 14; }")]
    [InlineData("public static long F() { Spec.Ensures<long>(r => r == Spec.Sum(1, 4, k => (long)k * 1_000_000_000), \"6e9\"); return 6_000_000_000L; }")]
    [InlineData("public static decimal F() { Spec.Ensures<decimal>(r => r == Spec.Sum(0, 3, k => k * 0.5m), \"0 + 0.5 + 1\"); return 1.5m; }")]
    public async Task EmptyAndConstantRanges_AreProved(string method) => await AssertProvedAsync("", method);

    [Fact]
    public async Task WrongTotal_IsRefutedWithACounterexample()
    {
        // The loop stops one item early: the invariant holds, the total misses the last item.
        var messages = await RefutedAsync("", """
            public static int Total(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 100 && xs.All(v => v >= 0 && v <= 1000), "Small items.");
                Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Length, k => xs[k]), "The total.");
                var total = 0;
                var i = 0;
                while (i + 1 < xs.Length)
                {
                    Spec.LoopInvariant(i >= 0 && i <= xs.Length && total >= 0 && total <= 1000 * i && total == Spec.Sum(0, i, k => xs[k]), "Running total.");
                    Spec.Decreases(xs.Length - i, "i goes up.");
                    total += xs[i];
                    i++;
                }
                return total;
            }
            """);
        Assert.Contains(messages, m => m.Contains("The total.", StringComparison.Ordinal) && m.Contains("ounterexample", StringComparison.Ordinal));
        Assert.DoesNotContain(messages, m => m.Contains("Running total.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WrongStep_BreaksTheInvariant()
    {
        var messages = await RefutedAsync("", """
            public static int Total(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 100 && xs.All(v => v >= 0 && v <= 1000), "Small items.");
                var total = 0;
                for (var i = 0; i < xs.Length; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= xs.Length && total >= 0 && total <= 1001 * i && total == Spec.Sum(0, i, k => xs[k]), "Running total.");
                    Spec.Decreases(xs.Length - i, "i goes up.");
                    total += xs[i] + 1;
                }
                return total;
            }
            """);
        Assert.Contains(messages, m => m.Contains("Running total.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WrongConstantTotal_IsRefuted()
    {
        await RefutedAsync("", "public static int F() { Spec.Ensures<int>(r => r == Spec.Sum(0, 4, k => k * k), \"0+1+4+9\"); return 13; }");
    }

    [Theory]
    [InlineData("")]
    [InlineData("[UncheckedArithmetic]")]
    public async Task SumThatCanOverflow_IsRejected_InEveryMode(string attribute)
    {
        var messages = await RefutedAsync(attribute, """
            public static bool F(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 4, "Short.");
                Spec.Ensures<bool>(r => r == (Spec.Sum(0, xs.Length, k => xs[k]) >= 0), "Sign of the total.");
                return xs.Length >= 0 && Spec.Sum(0, xs.Length, k => xs[k]) >= 0;
            }
            """);
        Assert.Contains(messages, m => m.Contains("Spec.Sum must fit in int", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LongTerms_AvoidTheIntOverflow()
    {
        await AssertProvedAsync("", """
            public static bool F(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 4, "Short.");
                Spec.Ensures<bool>(r => r == (Spec.Sum(0, xs.Length, k => (long)xs[k]) >= 0), "Sign of the total.");
                return Spec.Sum(0, xs.Length, k => (long)xs[k]) >= 0;
            }
            """);
    }

    [Fact]
    public async Task NarrowTerms_FitWhenTheLengthIsBounded()
    {
        // 1000 byte terms add up to at most 255000, so the int sum cannot overflow, with no loop.
        await AssertProvedAsync("", """
            public static bool F(ImmutableArray<byte> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 1000, "Short.");
                Spec.Ensures<bool>(r => r == (Spec.Sum(0, xs.Length, k => xs[k]) >= 0), "Sign of the total.");
                return Spec.Sum(0, xs.Length, k => xs[k]) >= 0;
            }
            """);
    }

    [Fact]
    public async Task TermArithmetic_IsChecked()
    {
        var messages = await RefutedAsync("", "public static long F(int n) { Spec.Requires(n >= 0 && n <= 10, \"p\"); Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)(k * 1_000_000_000)), \"p\"); return 0; }");
        Assert.Contains(messages, m => m.Contains("Quantified lambda safety condition", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DecimalLedger_IsProved()
    {
        await AssertProvedAsync("", """
            public static decimal Balance(ImmutableArray<decimal> amounts)
            {
                Spec.Requires(!amounts.IsDefault && amounts.Length <= 1000 &&
                    amounts.All(a => a >= -1_000_000m && a <= 1_000_000m), "Bounded amounts.");
                Spec.Ensures<decimal>(r => r == Spec.Sum(0, amounts.Length, k => amounts[k]), "The balance.");
                var total = 0m;
                for (var i = 0; i < amounts.Length; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= amounts.Length &&
                        total >= -1_000_000m * i && total <= 1_000_000m * i &&
                        total == Spec.Sum(0, i, k => amounts[k]), "Running balance.");
                    Spec.Decreases(amounts.Length - i, "i goes up.");
                    total += amounts[i];
                }
                return total;
            }
            """);
    }

    [Fact]
    public async Task DecimalWrongTotal_IsRefuted()
    {
        var messages = await RefutedAsync("", """
            public static decimal Balance(ImmutableArray<decimal> amounts)
            {
                Spec.Requires(!amounts.IsDefault && amounts.Length <= 1000 &&
                    amounts.All(a => a >= -1_000_000m && a <= 1_000_000m), "Bounded amounts.");
                Spec.Ensures<decimal>(r => r == Spec.Sum(0, amounts.Length, k => amounts[k]), "The balance.");
                var total = 0m;
                for (var i = 0; i < amounts.Length; i++)
                {
                    Spec.LoopInvariant(i >= 0 && i <= amounts.Length &&
                        total >= -1_000_000m * i && total <= 1_000_000m * i &&
                        total == Spec.Sum(0, i, k => amounts[k]), "Running balance.");
                    Spec.Decreases(amounts.Length - i, "i goes up.");
                    total += amounts[i];
                }
                return amounts.Length > 2 ? total - 0.01m : total;
            }
            """);
        Assert.Contains(messages, m => m.Contains("The balance.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LedgerPost_KeepsTheBalanceEqualToTheSumOfTheEntries()
    {
        // The new entries agree with the old ones below the old length, so by the frame lemma the two sums agree there,
        // and one unfolding adds the new entry.
        var source = """
            using System.Collections.Immutable;
            using Verifiable.Contracts;

            public sealed record Ledger(ImmutableArray<long> Entries, long Balance);

            [Verifiable]
            public static class Books
            {
                public static Ledger Post(Ledger ledger, long amount)
                {
                    Spec.Requires(ledger is not null && !ledger.Entries.IsDefault && ledger.Entries.Length < 1000, "A ledger with room.");
                    Spec.Requires((decimal)ledger.Balance == Spec.Sum(0, ledger.Entries.Length, k => (decimal)ledger.Entries[k]), "Balanced.");
                    Spec.Requires(amount >= -1_000_000 && amount <= 1_000_000 && ledger.Balance >= -1_000_000_000 && ledger.Balance <= 1_000_000_000, "Bounded.");
                    Spec.Ensures<Ledger>(r => r is not null && !r.Entries.IsDefault &&
                        (decimal)r.Balance == Spec.Sum(0, r.Entries.Length, k => (decimal)r.Entries[k]), "Still balanced.");
                    return new Ledger(ledger.Entries.Add(amount), ledger.Balance + amount);
                }

                public static Ledger PostWrong(Ledger ledger, long amount)
                {
                    Spec.Requires(ledger is not null && !ledger.Entries.IsDefault && ledger.Entries.Length < 1000, "A ledger with room.");
                    Spec.Requires((decimal)ledger.Balance == Spec.Sum(0, ledger.Entries.Length, k => (decimal)ledger.Entries[k]), "Balanced.");
                    Spec.Requires(amount >= -1_000_000 && amount <= 1_000_000 && ledger.Balance >= -1_000_000_000 && ledger.Balance <= 1_000_000_000, "Bounded.");
                    Spec.Ensures<Ledger>(r => r is not null && !r.Entries.IsDefault &&
                        (decimal)r.Balance == Spec.Sum(0, r.Entries.Length, k => (decimal)r.Entries[k]), "Still balanced (wrong).");
                    return new Ledger(ledger.Entries.Add(amount), ledger.Balance - amount);
                }
            }
            """;
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        var errors = diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "AD0001").ToList();
        Assert.True(errors.All(d => d.Id == "VER102" && d.GetMessage().Contains("PostWrong", StringComparison.Ordinal)), Describe(errors));
        Assert.Contains(errors, d => d.GetMessage().Contains("Still balanced (wrong).", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SumInsideForAll_IsLiftedAndProved()
    {
        await AssertProvedAsync("", """
            public static bool F(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 100 && xs.All(v => v >= 0 && v <= 1000), "Small items.");
                Spec.Requires(Spec.ForAll(0, xs.Length + 1, j => Spec.Sum(0, j, k => (long)xs[k]) <= 100_000), "Small prefixes.");
                Spec.Ensures<bool>(r => r == Spec.ForAll(0, xs.Length, j => Spec.Sum(0, j + 1, k => (long)xs[k]) - Spec.Sum(0, j, k => (long)xs[k]) == xs[j]), "Each step adds one item.");
                return true;
            }
            """);
    }

    [Fact]
    public async Task SumInsideASum_IsLowered_AndNotProvedWrongly()
    {
        // The inner sum mentions the outer index, so it is a function of it; it gets no unfolding steps, so this true
        // fact is not proved, but it is translated (no VER101, no Z3 error).
        var errors = await AnalyzeAsync("", "public static long F() { Spec.Ensures<long>(r => r == Spec.Sum(0, 2, i => Spec.Sum(0, 2, j => (long)(i + j))), \"(0+1)+(1+2)\"); return 4; }");
        Assert.DoesNotContain(errors, d => d.Id is "VER101" or "AD0001" || d.GetMessage().Contains("Z3 returned Error", StringComparison.Ordinal));
        var wrong = await AnalyzeAsync("", "public static long F() { Spec.Ensures<long>(r => r == Spec.Sum(0, 2, i => Spec.Sum(0, 2, j => (long)(i + j))), \"(0+1)+(1+2)\"); return 5; }");
        Assert.NotEmpty(wrong);
    }

    [Fact]
    public async Task TermThatWrites_IsRejected()
    {
        var errors = await AnalyzeAsync("", """
            public static int F()
            {
                Spec.Ensures<int>(r => r == 3, "Wrong: last is 2 after the sum.");
                var last = 0;
                var total = Spec.Sum(0, 3, k => last = k);
                return total + last;
            }
            """);
        Assert.True(errors.Any(d => d.Severity == DiagnosticSeverity.Error), "accepted");
        Assert.Contains(errors, d => d.Severity == DiagnosticSeverity.Error && d.Id != "VER102");
    }

    [Theory]
    [InlineData("var ok = Spec.ForAll(0, 3, k => (last = k) >= 0);")]
    [InlineData("var ok = Spec.Exists(0, 3, k => (last = k) >= 5);")]
    [InlineData("var ok = ImmutableArray.Create(0, 1, 2).All(k => (last = k) >= 0);")]
    [InlineData("var ok = Spec.ForAll(0, 3, k => last++ >= 0);")]
    public async Task QuantifierLambdaThatWrites_IsRejected(string statement)
    {
        var errors = await AnalyzeAsync("", $$"""
            public static int F()
            {
                Spec.Ensures<int>(r => r == 0, "Wrong: the lambda wrote last.");
                var last = 0;
                {{statement}}
                return last;
            }
            """);
        Assert.Contains(errors, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task SumInsideALinqLambda_IsRejectedAsUnsupported()
    {
        var errors = await AnalyzeAsync("", """
            public static bool F(ImmutableArray<int> xs)
            {
                Spec.Requires(!xs.IsDefault && xs.Length <= 10, "Short.");
                Spec.Ensures<bool>(r => r == xs.All(v => Spec.Sum(0, 3, k => (long)v) >= 0), "p");
                return true;
            }
            """);
        Assert.Contains(errors, d => d.Id == "VER101" && d.GetMessage().Contains("Spec.Sum inside the lambda of a LINQ query", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InductiveFact_IsNotProved()
    {
        // Needs induction over n: Z3 gives up (or the analysis reports it as not proved), never a false proof.
        var errors = await AnalyzeAsync("", "public static int F(int n) { Spec.Requires(n >= 0 && n <= 1000, \"p\"); Spec.Ensures<int>(r => r == Spec.Sum(0, n, k => 1), \"n ones\"); return n; }");
        Assert.NotEmpty(errors);
    }

    // ---------------------------------------------------------------------------------------------
    // Items with their own rules (#124): a term that reads an element of a valid sequence is bounded by the
    // element type's IsValid / [Invariant]s, so the sum's overflow check sees those bounds.
    // ---------------------------------------------------------------------------------------------

    private static async Task<List<Diagnostic>> AnalyzeSourceAsync(string source)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(source, new VerifiableGatekeeperAnalyzer(), new VerifiableSmtAnalyzer());
        return diags.Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "VER103" or "AD0001").ToList();
    }

    private static string AmountSource(string isValid) => $$"""
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        namespace Repro;
        [TypeAlias<decimal>("An amount.")]
        public readonly partial record struct Amount { public static bool IsValid(decimal value) => {{isValid}}; }
        [Verifiable]
        public sealed record Basket(ImmutableArray<Amount> Amounts)
        {
            [Invariant("The total is never negative.")]
            public bool TotalNotNegative => Amounts.IsDefault || Spec.Sum(0, Amounts.Length, i => Amounts[i].Value) >= 0m;
        }
        [Verifiable]
        public static class Totals
        {
            public static decimal Total(ImmutableArray<Amount> amounts)
            {
                Spec.Requires(!amounts.IsDefault, "A real list.");
                return Spec.Sum(0, amounts.Length, i => amounts[i].Value);
            }
        }
        """;

    [Fact]
    public async Task SumOfAliasItems_FitsBecauseOfTheAliasRule()
    {
        // The repro of #124: each amount is at most 1000, so Length * 1000 fits in decimal.
        var errors = await AnalyzeSourceAsync(AmountSource("value >= 0m && value <= 1000m"));
        Assert.True(errors.Count == 0, Describe(errors));
    }

    [Fact]
    public async Task SumOfAliasItems_WithoutAnUpperBound_IsStillRefuted()
    {
        // Same shape, but an amount has no upper bound: the sum can overflow, in both members.
        var errors = await AnalyzeSourceAsync(AmountSource("value >= 0m"));
        Assert.True(errors.All(d => d.Id == "VER102"), Describe(errors));
        Assert.Equal(2, errors.Count(d => d.GetMessage().Contains("Spec.Sum must fit in decimal", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SumOfIntAliasItems_InAnIntSum_IsStillRefuted()
    {
        // 2^31 - 1 items of 1000 do not fit in an int: the item rule does not make an int sum safe.
        var errors = await AnalyzeSourceAsync("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [TypeAlias<int>("A count.")]
            public readonly partial record struct Count { public static bool IsValid(int value) => value >= 0 && value <= 1000; }
            [Verifiable]
            public static class Totals
            {
                public static int Total(ImmutableArray<Count> counts)
                {
                    Spec.Requires(!counts.IsDefault, "A real list.");
                    return Spec.Sum(0, counts.Length, i => counts[i].Value);
                }
            }
            """);
        Assert.Contains(errors, d => d.Id == "VER102" && d.GetMessage().Contains("Spec.Sum must fit in int", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SumOfLongAliasItems_InALongSum_IsProved()
    {
        var errors = await AnalyzeSourceAsync("""
            using System.Collections.Immutable;
            using Verifiable.Contracts;
            [TypeAlias<long>("Cents.")]
            public readonly partial record struct Cents { public static bool IsValid(long value) => value >= -1_000_000 && value <= 1_000_000; }
            [Verifiable]
            public static class Totals
            {
                public static long Total(ImmutableArray<Cents> xs)
                {
                    Spec.Requires(!xs.IsDefault, "A real list.");
                    return Spec.Sum(0, xs.Length, i => xs[i].Value);
                }
            }
            """);
        Assert.True(errors.Count == 0, Describe(errors));
    }

    private static string OrderSource(string unitPriceRule) => $$"""
        using System.Collections.Immutable;
        using Verifiable.Contracts;
        namespace Shop;
        [TypeAlias<int>("A quantity is from 1 to 100.")]
        public readonly partial record struct Quantity { public static bool IsValid(int value) => value >= 1 && value <= 100; }
        [TypeAlias<decimal>("A unit price.")]
        public readonly partial record struct UnitPrice { public static bool IsValid(decimal value) => {{unitPriceRule}}; }
        [Verifiable]
        public sealed record Line(Quantity Quantity, UnitPrice UnitPrice, decimal Amount)
        {
            [Invariant("The amount is the quantity times the unit price.")]
            public bool AmountIsQuantityTimesPrice => Amount == Quantity.Value * UnitPrice.Value;
        }
        [Verifiable]
        public sealed record Order(ImmutableArray<Line> Lines)
        {
            [Invariant("The total is never negative.")]
            public bool TotalNotNegative => Lines.IsDefault || Spec.Sum(0, Lines.Length, i => Lines[i].Amount) >= 0m;
        }
        [Verifiable]
        public static class Totals
        {
            public static decimal Total(Order order)
            {
                Spec.Requires(order is not null && !order.Lines.IsDefault, "An order.");
                return Spec.Sum(0, order.Lines.Length, i => order.Lines[i].Amount);
            }
        }
        """;

    [Fact]
    public async Task SumOfRecordItems_FitsBecauseOfTheirInvariants()
    {
        // Each line's amount is quantity * unit price by its invariant, so at most 100 * 1000.
        var errors = await AnalyzeSourceAsync(OrderSource("value >= 0m && value <= 1000m"));
        Assert.True(errors.Count == 0, Describe(errors));
    }

    [Fact]
    public async Task SumOfRecordItems_WithAnUnboundedField_IsStillRefuted()
    {
        var errors = await AnalyzeSourceAsync(OrderSource("value >= 0m"));
        Assert.True(errors.All(d => d.Id == "VER102"), Describe(errors));
        Assert.Contains(errors, d => d.GetMessage().Contains("Spec.Sum must fit in decimal", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------
    // Run time: the exact sum, with an overflow only when the sum itself does not fit.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Runtime_EmptyAndReversedRanges_AreZero()
    {
        Assert.Equal(0, Spec.Sum(3, 3, k => 1));
        Assert.Equal(0, Spec.Sum(5, 2, k => 1));
        Assert.Equal(0L, Spec.Sum(5, 2, k => 1L));
        Assert.Equal(0m, Spec.Sum(5, 2, k => 1m));
    }

    [Fact]
    public void Runtime_Int_PartialSumsDoNotOverflow_TheTotalDoes()
    {
        int[] xs = [int.MaxValue, 1, -1];
        Assert.Equal(int.MaxValue, Spec.Sum(0, xs.Length, k => xs[k]));
        Assert.Throws<OverflowException>(() => Spec.Sum(0, 2, k => xs[k]));
        int[] low = [int.MinValue, -1];
        Assert.Throws<OverflowException>(() => Spec.Sum(0, low.Length, k => low[k]));
        Assert.Equal(10, Spec.Sum(0, 5, k => k));
    }

    [Fact]
    public void Runtime_Long_PartialSumsDoNotOverflow_TheTotalDoes()
    {
        long[] xs = [long.MaxValue, long.MaxValue, -long.MaxValue, -long.MaxValue, 5];
        Assert.Equal(5L, Spec.Sum(0, xs.Length, k => xs[k]));
        Assert.Throws<OverflowException>(() => Spec.Sum(0, 2, k => xs[k]));
        Assert.Equal(6_000_000_000L, Spec.Sum(1, 4, k => (long)k * 1_000_000_000));
    }

    [Fact]
    public void Runtime_Decimal_IsExact_AndKeepsTheScale()
    {
        decimal[] xs = [decimal.MaxValue, 1m, -1m];
        Assert.Equal(decimal.MaxValue, Spec.Sum(0, xs.Length, k => xs[k]));
        Assert.Throws<OverflowException>(() => Spec.Sum(0, 2, k => xs[k]));
        Assert.Throws<OverflowException>(() => Spec.Sum(0, 2, k => decimal.MinValue));
        decimal[] ys = [1.0m, 2.00m, 0.5m];
        var total = Spec.Sum(0, ys.Length, k => ys[k]);
        Assert.Equal(3.5m, total);
        Assert.Equal((1.0m + 2.00m + 0.5m).ToString(System.Globalization.CultureInfo.InvariantCulture), total.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1.5m, Spec.Sum(0, 3, k => k * 0.5m));
        Assert.Equal(-0.3m, Spec.Sum(0, 3, k => -0.1m));
    }

    [Fact]
    public void Runtime_Decimal_AddsLikeALoop_AndKeepsPartialSumsPastMaxValueExactly()
    {
        // Rounding is that of decimal + one term at a time: 1e28 + 0.5 rounds to even (1e28), twice.
        decimal[] xs = [10_000_000_000_000_000_000_000_000_000m, 0.5m, 0.5m];
        Assert.Equal(10_000_000_000_000_000_000_000_000_000m, Spec.Sum(0, xs.Length, k => xs[k]));
        // A partial sum past MaxValue does not throw: it is kept exactly until the sum is back in range (#163).
        decimal[] over = [decimal.MaxValue, 1m, -1m];
        Assert.Equal(decimal.MaxValue, Spec.Sum(0, over.Length, k => over[k]));
        decimal[] twice = [decimal.MaxValue, decimal.MaxValue, -decimal.MaxValue, -decimal.MaxValue, 0.5m];
        Assert.Equal(0.5m, Spec.Sum(0, twice.Length, k => twice[k]));
        // Back in range, the exact partial sum is rounded as decimal + rounds it: MaxValue + 1 - 1.5 = MaxValue - 0.5
        // rounds to the even MaxValue - 1; MaxValue + 1 - 0.5 = MaxValue + 0.5 rounds to 2^96, past the range.
        decimal[] back = [decimal.MaxValue, 1m, -1.5m];
        Assert.Equal(79228162514264337593543950334m, Spec.Sum(0, back.Length, k => back[k]));
        decimal[] notBack = [decimal.MaxValue, 1m, -0.5m];
        Assert.Throws<OverflowException>(() => Spec.Sum(0, notBack.Length, k => notBack[k]));
        decimal[] fine = [decimal.MaxValue, 0.4m];
        Assert.Equal(decimal.MaxValue + 0.4m, Spec.Sum(0, fine.Length, k => fine[k]));
        decimal[] beyond = [decimal.MaxValue, 1m];
        Assert.Throws<OverflowException>(() => Spec.Sum(0, beyond.Length, k => beyond[k]));
    }

    [Fact]
    public void Runtime_Decimal_MatchesALoop()
    {
        var rng = new Random(1234);
        for (var run = 0; run < 4000; run++)
        {
            var n = rng.Next(0, 8);
            var xs = new decimal[n];
            for (var i = 0; i < n; i++)
            {
                xs[i] = run % 2 == 0
                    ? new decimal(rng.Next(), 0, 0, rng.Next(2) == 0, (byte)rng.Next(0, 6))
                    : new decimal(rng.Next(), rng.Next(), rng.Next(), rng.Next(2) == 0, (byte)rng.Next(0, 29));
            }

            decimal expected;
            try
            {
                expected = 0m;
                for (var i = 0; i < n; i++) expected += xs[i];
            }
            catch (OverflowException)
            {
                continue;
            }

            var actual = Spec.Sum(0, n, k => xs[k]);
            Assert.Equal(expected, actual);
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), actual.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}
