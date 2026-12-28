using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Analyzers.Smt;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// When Z3 cannot say whether a method's assumptions can hold, it is asked about short lists only. A yes settles the
/// question; a no does not.
/// </summary>
public class PremiseWitnessTests
{
    private const string TwoLists = """
        (declare-datatype Seq_2 ((mk-Seq_2 (seq_elems_2 (Array Int Int)) (seq_count_2 Int) (seq_id_2 Int))))
        (declare-const p_lines Seq_2)
        (declare-const p_limit Int)
        (declare-const p_others Seq_2)
        """;

    [Fact]
    public void EveryListParameter_IsAskedAboutEmpty_ThenWithOneItem()
    {
        var narrowed = PremiseWitness.Narrowed(TwoLists).ToList();

        Assert.Equal(2, narrowed.Count);
        Assert.All(narrowed, script => Assert.StartsWith(TwoLists, script, StringComparison.Ordinal));
        Assert.Equal(["(assert (= (seq_count_2 p_lines) 0))", "(assert (= (seq_count_2 p_others) 0))"], Added(narrowed[0]));
        Assert.Equal(["(assert (= (seq_count_2 p_lines) 1))", "(assert (= (seq_count_2 p_others) 1))"], Added(narrowed[1]));
    }

    [Fact]
    public void WithoutAListParameter_NothingMoreIsAsked() =>
        Assert.Empty(PremiseWitness.Narrowed("(declare-const p_limit Int)\n(declare-const ssa_1_list Seq_2)"));

    /// <summary>The rules ask for two items or more, so no short list meets them. That must not read as "cannot hold".</summary>
    [Fact]
    public async Task RulesThatNeedALongerList_AreNotCalledContradictory()
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync("""
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;

            [Verifiable]
            public sealed record Line(decimal Net, bool Paid);

            [Verifiable]
            public static class Filter
            {
                public static ImmutableList<Line> Unpaid(ImmutableList<Line> lines, decimal least)
                {
                    Spec.Requires(lines.Count >= 2, "Two or more.");
                    Spec.Ensures<ImmutableList<Line>>(r => Spec.ForAll(0, r.Count, k => !r[k].Paid && r[k].Net >= least), "Only unpaid lines.");
                    return lines.Where(l => !l.Paid && l.Net >= least).ToImmutableList();
                }
            }
            """, new VerifiableSmtAnalyzer());

        Assert.DoesNotContain(diagnostics, d => string.Equals(d.Id, "VER105", StringComparison.Ordinal));
    }

    /// <summary>A guarantee that no value meets is still reported beside a filter.</summary>
    [Fact]
    public async Task AContradiction_IsStillReported()
    {
        var diagnostics = await AnalyzerTestHarness.AnalyzeAsync("""
            using System.Collections.Immutable;
            using System.Linq;
            using Verifiable.Contracts;

            [Verifiable]
            public sealed record Line(decimal Net, bool Paid);

            [Verifiable]
            public static class Filter
            {
                public static ImmutableList<Line> Unpaid(ImmutableList<Line> lines, decimal least)
                {
                    Spec.Requires(lines.Count > 3 && lines.Count < 2, "Impossible.");
                    Spec.Ensures<ImmutableList<Line>>(r => Spec.ForAll(0, r.Count, k => r[k].Paid), "Wrong, and vacuously proved.");
                    return lines.Where(l => !l.Paid && l.Net >= least).ToImmutableList();
                }
            }
            """, new VerifiableSmtAnalyzer());

        Assert.Contains(diagnostics, d => string.Equals(d.Id, "VER105", StringComparison.Ordinal));
    }

    /// <summary>A busy machine can run out of time on an easy question. Remembering that would fail every later use of it.</summary>
    [Theory]
    [InlineData(5_000_202, true)]
    [InlineData(2_150, false)]
    [InlineData(0, false)]
    public void OnlyASpentWorkBudget_IsRemembered(long steps, bool remembered) =>
        Assert.Equal(remembered, VerifiableSmtAnalyzer.SpentItsWork(new SmtQueryResult(SmtStatus.Unknown, "", new Dictionary<string, string>(StringComparer.Ordinal), ErrorMessage: null, steps)));

    private static string[] Added(string script) => script[TwoLists.Length..].Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
