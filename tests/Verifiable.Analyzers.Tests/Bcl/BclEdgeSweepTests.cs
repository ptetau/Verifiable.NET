using System;
using System.Globalization;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Verifiable.Analyzers.Tests.Bcl;

/// <summary>
/// Issue #335: the deterministic edge sweep of the modelled manifest entries (see <see cref="BclEdgeSweep"/>).
/// <see cref="BclManifestTests.EveryModelledEntry_HasAnEdgeSweep"/> checks that every modelled entry has a plan; this class checks that the
/// plans are deterministic, and that they hold the combination that #314 needed.
/// </summary>
public class BclEdgeSweepTests(ITestOutputHelper output)
{
    private const string GetOffset = "M:System.Index.GetOffset(System.Int32)";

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
}
