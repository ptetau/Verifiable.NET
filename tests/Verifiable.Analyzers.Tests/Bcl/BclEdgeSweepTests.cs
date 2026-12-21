using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #335: the deterministic edge sweep of the modelled manifest entries (see <see cref="BclEdgeSweep"/>). The plans are checked by
/// <see cref="BclManifestTests.EveryModelledEntry_HasAnEdgeSweep"/>; this class runs them against the CLR and shows the comparison is real.
/// Set <c>VERIFIABLE_BCL_SWEEP_ONLY</c> to a part of a documentation ID to run only the entries that contain it (for work on one family).
/// </summary>
public class BclEdgeSweepTests(ITestOutputHelper output)
{
    private const string GetOffset = "M:System.Index.GetOffset(System.Int32)";

    private static IEnumerable<BclEdgeSweep.Plan> Selected()
    {
        var only = Environment.GetEnvironmentVariable("VERIFIABLE_BCL_SWEEP_ONLY") ?? "";
        return BclEdgeSweep.Plans().Values.Where(p => p.Entry.DocId.Contains(only, StringComparison.Ordinal));
    }

    [Fact]
    public void Plans_AreDeterministic_AndCoverEveryValueOfEveryParameter()
    {
        var plans = BclEdgeSweep.Plans();
        Assert.NotEmpty(plans);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{plans.Count} entries planned, {plans.Values.Sum(p => p.Cases.Count)} calls"));
        Assert.All(plans.Values, p => Assert.True(p.CoversEveryValue(), p.Entry.DocId));
        Assert.All(plans.Values, p => Assert.True(p.Cases.Count <= Math.Max(BclEdgeSweep.FullProductLimit, p.Domains.Sum(d => d.Count) * 2 + 2), p.Entry.DocId));

        // The same entry planned again gives the same calls, in the same order: nothing is random.
        foreach (var plan in plans.Values.Where((_, i) => i % 40 == 0))
        {
            var again = BclEdgeSweep.Build(plan.Entry, plan.Candidate, out _);
            Assert.NotNull(again);
            Assert.Equal(plan.Cases.Select(c => c.Inline), again.Cases.Select(c => c.Inline), StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Sweep_AnalyzerAgreesWithClr_OnEveryModelledEntry()
    {
        var watch = Stopwatch.StartNew();
        var plans = Selected().ToList();
        var report = BclEdgeSweepRunner.Run(plans);
        output.WriteLine($"{plans.Count} entries: {report} in {watch.Elapsed}; {report.InexactByEntry.Count} entries where the model states less than the CLR returns");

        output.WriteLine("unpinned: " + string.Join("; ", report.Unpinned.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value.ToString(CultureInfo.InvariantCulture))));
        var withoutCall = plans.Where(p => !report.ConclusivePerEntry.ContainsKey(p.Entry.DocId)).Select(p => p.Entry.DocId + "  " + report.FirstRefusal.GetValueOrDefault(p.Entry.DocId)).ToList();
        var problems = report.Mismatches.Select(m => "MISMATCH " + m).Concat(withoutCall.Select(m => "NO CONCLUSIVE CALL " + m)).ToList();
        problems.AddRange(new[] { report.CompileProblem() }.OfType<string>());
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VERIFIABLE_BCL_SWEEP_ONLY")))
        {
            problems.AddRange(new[] { report.ConclusiveFloorProblem(), report.UnpinnedProblem(), report.InexactProblem() }.OfType<string>());
        }

        Assert.True(problems.Count == 0, $"{report.Mismatches.Count} mismatches, {withoutCall.Count} entries with no call the analyzer decided:\n" + string.Join('\n', problems.Take(30)));
    }

    /// <summary>
    /// #314: <c>(^1).GetOffset(int.MinValue)</c> is <c>int.MaxValue</c> on the CLR (the subtraction wraps), and the model once computed
    /// <c>-2147483649</c> and proved a negative result. Random sampling reached that pair in about 0.05% of the programs. The sweep has it by
    /// construction: both values are edges of their types and the pair is in the cross product.
    /// </summary>
    [Fact]
    public void TheSweepOfGetOffset_HoldsTheCombinationOf314()
    {
        var plan = BclEdgeSweep.Plans()[GetOffset];
        var wrapping = plan.Cases.Where(c => c.Args is ["^1", "int.MinValue"]).ToList();
        Assert.Single(wrapping);
        Assert.Contains(plan.Cases, c => c.Args is ["^2", "int.MinValue"]);
        Assert.Contains(plan.Cases, c => c.Args is ["^1", "-2147483647"]);
    }

    /// <summary>
    /// The comparison is not vacuous. For the call of #314 the CLR returns <c>int.MaxValue</c> and the analyzer agrees today (no mismatch).
    /// The buggy model said the result was negative. Told that the CLR returned a negative number, the oracle reports the disagreement, which
    /// is what it would have reported for the buggy model: a result the analyzer proves false (<c>r != clr</c> is proved) is a false proof.
    /// </summary>
    [Fact]
    public void TheComparison_ReportsAFalseProof_ForTheCallOf314()
    {
        var plan = BclEdgeSweep.Plans()[GetOffset];
        var only = plan with { Cases = plan.Cases.Where(c => c.Args is ["^1", "int.MinValue"]).ToList() };

        var real = BclEdgeSweepRunner.Run([only]);
        Assert.Empty(real.Mismatches);
        Assert.Equal(1, real.ConclusivePerEntry[GetOffset]);

        var negative = BclEdgeSweepRunner.Run([only], (_, outcome) => outcome with { Value = -1 });
        var mismatch = Assert.Single(negative.Mismatches);
        Assert.Contains("false proof", mismatch, StringComparison.Ordinal);
        Assert.Contains("CLR returned -1", mismatch, StringComparison.Ordinal);
    }

    [Fact]
    public void TheComparison_ReportsAMissedThrow_AndAWrongValue_AcrossTheCallsOfOneEntry()
    {
        var plan = BclEdgeSweep.Plans()[GetOffset];

        // Every call is told it threw: the analyzer refutes no obligation for most of them, which is a missed throw.
        var threw = BclEdgeSweepRunner.Run([plan], (_, outcome) => new BclEdgeSweepRunner.Outcome(Value: null, Exception: "ArgumentOutOfRangeException", ValueType: outcome.ValueType));
        Assert.Contains(threw.Mismatches, m => m.Contains("missed throw", StringComparison.Ordinal));

        // Every call is told the CLR returned 12345: nearly every call disagrees (the few the analyzer refuses or cannot decide are not counted).
        var wrong = BclEdgeSweepRunner.Run([plan], (_, outcome) => outcome with { Value = 12345 });
        Assert.True(wrong.Mismatches.Count > plan.Cases.Count / 2, $"{wrong.Mismatches.Count} of {plan.Cases.Count}");
    }

    /// <summary>
    /// A shift or rotate count is masked by the width of the type, so the counts around 32 and 64 are the edges (31, 32, 33, 63, 64). They must
    /// reach every rotate and shift entry, whatever the parameter is called (<c>offset</c> on <c>BitOperations</c>, <c>rotateAmount</c> on
    /// the integer types, <c>shiftAmount</c> on the operators).
    /// </summary>
    [Fact]
    public void EveryRotateAndShiftEntry_HasTheWidthCountsAmongItsValues()
    {
        string[] names = ["RotateLeft(", "RotateRight(", "op_LeftShift(", "op_RightShift(", "op_UnsignedRightShift("];
        var shifting = BclEdgeSweep.Plans().Values.Where(p => names.Any(n => p.Entry.DocId.Contains(n, StringComparison.Ordinal))).ToList();
        Assert.True(shifting.Count >= 18, $"{shifting.Count} rotate and shift entries");
        string[] counts = ["31", "32", "33", "63", "64"];
        var without = shifting.Where(p => !p.Domains.Any(d => counts.All(c => d.Contains(c, StringComparer.Ordinal))))
            .Select(p => p.Entry.DocId).ToList();
        Assert.True(without.Count == 0, $"{without.Count} entries without the width counts:\n" + string.Join('\n', without));
    }

    /// <summary>A refused or undecided call is not a mismatch, so the share of decided calls must not collapse without a test going red.</summary>
    [Fact]
    public void TheConclusiveShare_HasAFloor()
    {
        var thin = new BclEdgeSweepRunner.Report { Cases = 100, Conclusive = 50, Refused = 45, Undecided = 5 };
        Assert.Contains("50%", thin.ConclusiveFloorProblem(), StringComparison.Ordinal);
        var enough = new BclEdgeSweepRunner.Report { Cases = 100, Conclusive = BclEdgeSweepRunner.Report.MinimumConclusivePercent, Refused = 20 };
        Assert.Null(enough.ConclusiveFloorProblem());
    }

    /// <summary>A call that stops compiling is in neither the floor nor the mismatch list, so it is reported on its own.</summary>
    [Fact]
    public void ACallThatDoesNotCompile_IsReported()
    {
        var plan = BclEdgeSweep.Plans()[GetOffset];
        var broken = plan with { Cases = [plan.Cases[0] with { Inline = "return notDeclared;", Locals = "return notDeclared;" }] };
        var report = BclEdgeSweepRunner.Run([broken]);
        Assert.Contains("did not compile", report.CompileProblem(), StringComparison.Ordinal);
        Assert.Null(BclEdgeSweepRunner.Run([plan with { Cases = [plan.Cases[0]] }]).CompileProblem());
    }

    /// <summary>The unpinned result types are an exact list: a type that is not listed, or a different count, is a problem.</summary>
    [Fact]
    public void TheUnpinnedResultTypes_AreAnExactList()
    {
        var report = new BclEdgeSweepRunner.Report();
        Assert.NotNull(report.UnpinnedProblem());
        var inexact = new BclEdgeSweepRunner.Report();
        for (var i = 0; i < BclEdgeSweepRunner.Report.KnownInexactEntries; i++)
        {
            inexact.InexactByEntry["M:Entry" + i.ToString(CultureInfo.InvariantCulture)] = ["x"];
        }

        Assert.Null(inexact.InexactProblem());
        inexact.InexactByEntry["M:One.More"] = ["x"];
        Assert.NotNull(inexact.InexactProblem());
        foreach (var known in BclEdgeSweepRunner.Report.KnownUnpinned)
        {
            report.Unpinned[known.Key] = known.Value.Calls;
        }

        Assert.Null(report.UnpinnedProblem());
        report.Unpinned["System.IntPtr"] = 1;
        Assert.Contains("System.IntPtr", report.UnpinnedProblem(), StringComparison.Ordinal);
    }

    /// <summary>
    /// A wide integer above the <c>long</c> range is pinned by a form the analyzer models, so a wrong model there is caught at an interior
    /// value, not only at <c>MinValue</c> and <c>MaxValue</c>. Told the CLR returned a value above the range, the oracle reports false proofs
    /// instead of leaving the calls refused.
    /// </summary>
    [Theory]
    [InlineData("System.Int128.op_Addition(")]
    [InlineData("System.UInt128.op_Addition(")]
    public void AWrongWideInteger_AboveTheLongRange_IsReported(string member)
    {
        var plan = BclEdgeSweep.Plans().Values.First(p => p.Entry.DocId.Contains(member, StringComparison.Ordinal));
        var wrong = BclEdgeSweepRunner.Run([plan], (_, outcome) => outcome with { Value = outcome.Value is Int128 ? (Int128.One << 100) + 5 : (UInt128.One << 100) + 5 });
        Assert.Contains(wrong.Mismatches, m => m.Contains("false proof", StringComparison.Ordinal));
        Assert.Empty(wrong.Unpinned);
    }

    /// <summary>A result the analyzer cannot be asked about is not compared, so it is counted as unpinned (and must be listed with its reason).</summary>
    [Fact]
    public void AResultTheAnalyzerRefusesToPin_IsCountedAsUnpinned()
    {
        var plan = BclEdgeSweep.Plans().Values.First(p => p.Entry.DocId.Contains("KeyValuePair`2.#ctor", StringComparison.Ordinal));
        var report = BclEdgeSweepRunner.Run([plan]);
        Assert.True(report.Unpinned.Keys.Any(k => k.Contains("KeyValuePair", StringComparison.Ordinal)), string.Join(", ", report.Unpinned.Keys));
    }
}
