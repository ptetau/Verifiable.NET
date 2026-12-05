using System;
using System.Linq;
using System.Threading.Tasks;
using Verifiable.Core;
using Xunit;

namespace Verifiable.Analyzers.Tests;

/// <summary>
/// The <c>VER007</c> per-statement transfer rules, now in the kernel (src/Verifiable.Core/LinearTransfer.cs):
/// their proofs can fail, they make the same decisions the analyzer used to make inline, and the analyzer
/// still reports what it reported before.
/// </summary>
public class LinearTransferTests
{
    private static readonly ObligationState[] AllStates = Enum.GetValues<ObligationState>();

    // ---------------------------------------------------------------------------------------------
    // Break tests: each one breaks a transfer rule on purpose and checks that its proof fails.
    // ---------------------------------------------------------------------------------------------

    private const string ConsumeRule = """
            internal static ObligationState Consume(ObligationState state)
            {
                Spec.Ensures<ObligationState>(
                    r => Spec.Implies(!ObligationLattice.IsSinkParameter(state), r == ObligationState.Consumed),
                    "After a token is consumed it counts as consumed on every path, whatever it was before.");
                Spec.Ensures<ObligationState>(
                    r => Spec.Implies(ObligationLattice.IsSinkParameter(state), r == ObligationState.SinkParameterPassedOn),
                    "A sink method's own parameter stays a sink parameter when it is passed on, so it is never reported as leaked, but it is marked as passed on.");

                return ObligationLattice.IsSinkParameter(state) ? ObligationState.SinkParameterPassedOn : ObligationState.Consumed;
            }
        """;

    // A consume rule rewritten together with its contract, so only the monotonicity lemma can object:
    // a sink parameter that is passed on would come back live, below what a live token turns into.
    private const string NonMonotoneConsumeRule = """
            internal static ObligationState Consume(ObligationState state)
            {
                return ObligationLattice.IsSinkParameter(state) ? ObligationState.Live : ObligationState.Consumed;
            }
        """;

    // The known gap before #205, written back together with a matching contract: a token consumed on only some
    // paths is consumed again without a report. Only the merge lemma can object.
    private const string ConsumeEventRule = """
            internal static TransferEvent ConsumeEvent(ObligationState state)
            {
                Spec.Ensures<TransferEvent>(
                    r => (r == TransferEvent.DoubleConsume) == (state == ObligationState.Consumed),
                    "Consuming a token is a double consumption exactly when it was already consumed on every path.");
                Spec.Ensures<TransferEvent>(
                    r => (r == TransferEvent.MaybeDoubleConsume) == (ObligationLattice.ConsumedOnSomePath(state) && state != ObligationState.Consumed),
                    "Consuming a token is a possible double consumption exactly when it may already have been consumed on some path, but not on all.");
                Spec.Ensures<TransferEvent>(
                    r => (r == TransferEvent.Ok) == !ObligationLattice.ConsumedOnSomePath(state),
                    "Consuming a token is fine exactly when no path reaching here has consumed it yet.");

                return state == ObligationState.Consumed
                    ? TransferEvent.DoubleConsume
                    : (ObligationLattice.ConsumedOnSomePath(state) ? TransferEvent.MaybeDoubleConsume : TransferEvent.Ok);
            }
        """;

    private const string OnlyEveryPathConsumeEventRule = """
            internal static TransferEvent ConsumeEvent(ObligationState state)
            {
                return state == ObligationState.Consumed ? TransferEvent.DoubleConsume : TransferEvent.Ok;
            }
        """;

    public static TheoryData<string, string, string, string> TransferBugs => new()
    {
        { "LinearTransfer.cs", "return sinkMethod ? ObligationState.SinkParameter : ObligationState.Live;", "return ObligationState.SinkParameter;", "LinearTransfer.Entry" },
        { "LinearTransfer.cs", "return ObligationLattice.IsSinkParameter(state) ? ObligationState.SinkParameterPassedOn : ObligationState.Consumed;\n    }\n\n    /// <summary>What consuming", "return ObligationLattice.IsSinkParameter(state) ? ObligationState.SinkParameterPassedOn : ObligationState.Live;\n    }\n\n    /// <summary>What consuming", "LinearTransfer.Consume" },
        { "LinearTransfer.cs", "return ObligationLattice.IsSinkParameter(state) ? ObligationState.SinkParameterPassedOn : ObligationState.Consumed;\n    }\n\n    /// <summary>What consuming", "return ObligationLattice.IsSinkParameter(state) ? ObligationState.SinkParameter : ObligationState.Consumed;\n    }\n\n    /// <summary>What consuming", "LinearTransfer.Consume" },
        { "LinearTransfer.cs", "? TransferEvent.DoubleConsume\n            : (ObligationLattice.ConsumedOnSomePath(state) ? TransferEvent.MaybeDoubleConsume : TransferEvent.Ok);", "? TransferEvent.DoubleConsume\n            : TransferEvent.Ok;", "LinearTransfer.ConsumeEvent" },
        { "LinearTransfer.cs", "? TransferEvent.DoubleConsume\n            : (ObligationLattice.ConsumedOnSomePath(state) ? TransferEvent.MaybeDoubleConsume : TransferEvent.Ok);", "? TransferEvent.DoubleConsume\n            : (state == ObligationState.SinkParameter ? TransferEvent.MaybeDoubleConsume : TransferEvent.Ok);", "LinearTransfer.ConsumeEvent" },
        { "LinearTransfer.cs", ConsumeEventRule.Replace("\r\n", "\n"), OnlyEveryPathConsumeEventRule.Replace("\r\n", "\n"), "TransferLaws.ConsumeReportSurvivesMerging" },
        { "ObligationLattice.cs", "? ObligationState.MaybeConsumed : ObligationState.MaybeLive));", "? ObligationState.MaybeLive : ObligationState.MaybeLive));", "ObligationLattice.Join" },
        { "ObligationLattice.cs", "? ObligationState.SinkParameterPassedOn : ObligationState.SinkParameter)", "? ObligationState.SinkParameter : ObligationState.SinkParameter)", "ObligationLattice.Join" },
        { "ObligationLattice.cs", "present == ObligationState.Live ? ObligationState.MaybeLive : present;", "present == ObligationState.Live || present == ObligationState.MaybeConsumed ? ObligationState.MaybeLive : present;", "ObligationLattice.JoinWithUntracked" },
        { "LinearTransfer.cs", "return state == ObligationState.Consumed ? TransferEvent.UseAfterConsume : TransferEvent.Ok;", "return state != ObligationState.Live ? TransferEvent.UseAfterConsume : TransferEvent.Ok;", "LinearTransfer.ReadEvent" },
        { "LinearTransfer.cs", "return ObligationLattice.IsSinkParameter(state) ? ObligationState.SinkParameterPassedOn : ObligationState.Consumed;\n    }\n\n    /// <summary>What <c>_ = token</c>", "return state;\n    }\n\n    /// <summary>What <c>_ = token</c>", "LinearTransfer.Discard" },
        { "LinearTransfer.cs", "return ObligationLattice.IsOutstanding(state) ? TransferEvent.DiscardedLive : TransferEvent.Ok;", "return state == ObligationState.Live ? TransferEvent.DiscardedLive : TransferEvent.Ok;", "LinearTransfer.DiscardEvent" },
        { "LinearTransfer.cs", "return ObligationState.Live;", "return state;", "LinearTransfer.Overwrite" },
        { "LinearTransfer.cs", "return ObligationLattice.IsOutstanding(state) ? TransferEvent.LeakOnOverwrite : TransferEvent.Ok;", "return state == ObligationState.Live ? TransferEvent.LeakOnOverwrite : TransferEvent.Ok;", "LinearTransfer.OverwriteEvent" },
        { "LinearTransfer.cs", ": (ObligationLattice.IsOutstanding(state) ? TransferEvent.PartialLeak : TransferEvent.Ok);", ": TransferEvent.Ok;", "LinearTransfer.ExitEvent" },
        { "LinearTransfer.cs", ": (ObligationLattice.IsOutstanding(state) ? TransferEvent.PartialLeak : TransferEvent.Ok);", ": (state == ObligationState.Consumed ? TransferEvent.Ok : TransferEvent.PartialLeak);", "LinearTransfer.ExitEvent" },
        { "LinearTransfer.cs", ": (ObligationLattice.IsOutstanding(state) ? TransferEvent.PartialLeak : TransferEvent.Ok);", ": (state == ObligationState.MaybeLive ? TransferEvent.PartialLeak : TransferEvent.Ok);", "LinearTransfer.ExitEvent" },
        { "LinearTransfer.cs", ConsumeRule.Replace("\r\n", "\n"), NonMonotoneConsumeRule.Replace("\r\n", "\n"), "TransferLaws.ConsumeIsMonotone" },
    };

    [Theory]
    [MemberData(nameof(TransferBugs))]
    public Task BrokenTransferRule_FailsItsProof(string file, string original, string broken, string expectedSymbol) =>
        new KernelSelfVerificationTests().BrokenKernel_FailsItsProof(file, original, broken, expectedSymbol);

    // ---------------------------------------------------------------------------------------------
    // Differential check: the kernel rules make the same decisions as the analyzer did before #205, when the
    // kernel state had four values and the analyzer kept its own "may already be consumed" flag beside it.
    // ---------------------------------------------------------------------------------------------

    private enum OldKernel { Consumed, Live, MaybeLive, SinkParameter }

    /// <summary>
    /// The old kernel rules and the analyzer's old flag rules, copied from both. A state was a pair of an old
    /// kernel state and the flag.
    /// </summary>
    private static class Old
    {
        public static OldKernel Join(OldKernel a, OldKernel b) =>
            a == b ? a : (a == OldKernel.SinkParameter || b == OldKernel.SinkParameter ? OldKernel.SinkParameter : OldKernel.MaybeLive);

        public static OldKernel JoinWithUntracked(OldKernel a) =>
            a is OldKernel.Consumed or OldKernel.SinkParameter ? a : OldKernel.MaybeLive;

        public static (OldKernel, bool) Join((OldKernel K, bool F) a, (OldKernel K, bool F) b) => (Join(a.K, b.K), a.F || b.F);

        public static (OldKernel, bool) JoinWithUntracked((OldKernel K, bool F) a) => (JoinWithUntracked(a.K), a.F);

        private static OldKernel ConsumeKernel(OldKernel k) => k == OldKernel.SinkParameter ? k : OldKernel.Consumed;

        // ConsumeSymbol: the state becomes consumed and the flag is set; a definite report when the kernel state was
        // Consumed, otherwise a possible one when the flag was set.
        public static ((OldKernel, bool) Next, (OldKernel, bool) WeakNext, bool Definite, bool Possible) Consume((OldKernel K, bool F) s) =>
            ((ConsumeKernel(s.K), true), (Join(s.K, ConsumeKernel(s.K)), true), s.K == OldKernel.Consumed, s.K != OldKernel.Consumed && s.F);

        // DiscardValue: reported when the token may be live; the token is gone afterwards and the flag is set.
        public static ((OldKernel, bool) Next, bool Reported) Discard((OldKernel K, bool F) s) =>
            ((ConsumeKernel(s.K), true), s.K is OldKernel.Live or OldKernel.MaybeLive);

        // AssignFreshLinearTarget: the variable holds a new live token and the flag is cleared.
        public static ((OldKernel, bool) Next, bool Reported) Overwrite((OldKernel K, bool F) s) =>
            ((OldKernel.Live, false), s.K is OldKernel.Live or OldKernel.MaybeLive);

        public static bool Read((OldKernel K, bool F) s) => s.K == OldKernel.Consumed;

        public static (bool Reported, bool Partial) Exit((OldKernel K, bool F) s) =>
            (s.K is OldKernel.Live or OldKernel.MaybeLive, s.K == OldKernel.MaybeLive);
    }

    /// <summary>
    /// The pairs the old analyzer could reach, and the new state each one is. Consumed always had the flag set
    /// (every consumption set it, and a merge or an untracked path kept it), and Live never did (a new token
    /// cleared it, and only two Live states merged to Live).
    /// </summary>
    private static readonly ((OldKernel K, bool F) Old, ObligationState New)[] Correspondence =
    [
        ((OldKernel.Consumed, true), ObligationState.Consumed),
        ((OldKernel.Live, false), ObligationState.Live),
        ((OldKernel.MaybeLive, false), ObligationState.MaybeLive),
        ((OldKernel.MaybeLive, true), ObligationState.MaybeConsumed),
        ((OldKernel.SinkParameter, false), ObligationState.SinkParameter),
        ((OldKernel.SinkParameter, true), ObligationState.SinkParameterPassedOn),
    ];

    private static ObligationState ToNew((OldKernel, bool) old) =>
        Correspondence.Single(c => c.Old == old).New;

    [Fact]
    public void KernelRules_AgreeWithTheOldKernelAndFlag_ForEveryReachableState()
    {
        Assert.Equal(AllStates.OrderBy(s => s), Correspondence.Select(c => c.New).OrderBy(s => s));

        Assert.Equal(ObligationState.SinkParameter, LinearTransfer.Entry(true));
        Assert.Equal(ObligationState.Live, LinearTransfer.Entry(false));

        foreach (var (old, s) in Correspondence)
        {
            var consume = Old.Consume(old);
            Assert.Equal(ToNew(consume.Next), LinearTransfer.Consume(s));
            Assert.Equal(ToNew(consume.WeakNext), ObligationLattice.Join(s, LinearTransfer.Consume(s)));
            var expectedConsume = consume.Definite ? TransferEvent.DoubleConsume : consume.Possible ? TransferEvent.MaybeDoubleConsume : TransferEvent.Ok;
            Assert.Equal(expectedConsume, LinearTransfer.ConsumeEvent(s));

            var discard = Old.Discard(old);
            Assert.Equal(ToNew(discard.Next), LinearTransfer.Discard(s));
            Assert.Equal(discard.Reported ? TransferEvent.DiscardedLive : TransferEvent.Ok, LinearTransfer.DiscardEvent(s));

            var overwrite = Old.Overwrite(old);
            Assert.Equal(ToNew(overwrite.Next), LinearTransfer.Overwrite(s));
            Assert.Equal(overwrite.Reported ? TransferEvent.LeakOnOverwrite : TransferEvent.Ok, LinearTransfer.OverwriteEvent(s));

            Assert.Equal(Old.Read(old) ? TransferEvent.UseAfterConsume : TransferEvent.Ok, LinearTransfer.ReadEvent(s));

            var exit = Old.Exit(old);
            var expectedExit = !exit.Reported ? TransferEvent.Ok : exit.Partial ? TransferEvent.PartialLeak : TransferEvent.Leak;
            Assert.Equal(expectedExit, LinearTransfer.ExitEvent(s));

            Assert.Equal(ToNew(Old.JoinWithUntracked(old)), ObligationLattice.JoinWithUntracked(s));
            foreach (var (old2, s2) in Correspondence)
            {
                Assert.Equal(ToNew(Old.Join(old, old2)), ObligationLattice.Join(s, s2));
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // End to end: what the analyzer reports for each transfer rule.
    // ---------------------------------------------------------------------------------------------

    private const string Preamble = """
        using Verifiable.Contracts;

        namespace LinearDomain;

        [MustConsume]
        public readonly record struct Token(int Id);

        public static class Flow
        {
            public static Token Make(int id) => new(id);

            [ConsumesObligation]
            public static void Sink(Token t) { }

        """;

    private const string Postamble = """

        }
        """;

    private const string NeverConsumed = "was never consumed before returning from this method";
    private const string MaybeNotConsumed = "may not be consumed on all execution paths before returning";
    private const string MaybeConsumedTwice = "may be consumed more than once: it was already consumed on some path that reaches here";

    public static TheoryData<string, string[]> Reports => new()
    {
        { "static void P(int id) { var t = Make(id); Sink(t); }", [] },
        { "static void P(int id) { var t = Make(id); Sink(t); Sink(t); }", ["was consumed more than once"] },
        { "static void P(Token t) { Sink(t); Sink(t); }", ["was consumed more than once"] },
        { "static void P(int id) { var t = Make(id); Sink(t); var u = t; Sink(u); }", ["was already consumed before assignment"] },
        { "static Token P(int id) { var t = Make(id); return t; }", [] },
        { "static Token P(int id) { var t = Make(id); Sink(t); return t; }", ["was already consumed before being returned"] },
        { "static void P(int id) { var t = Make(id); Sink(t); var n = t.Id; }", ["was used after being consumed or moved"] },
        { "static void P(int id) { var t = Make(id); var n = t.Id; Sink(t); }", [] },
        { "static void P(int id) { var t = Make(id); _ = t; }", ["was explicitly discarded with `_` without being consumed"] },
        { "static void P(bool c, int id) { var t = Make(id); if (c) Sink(t); _ = t; }", ["was explicitly discarded with `_` without being consumed"] },
        { "static void P(int id) { var t = Make(id); Sink(t); _ = t; }", [] },
        { "static void P(int id) { var t = Make(id); t = Make(id + 1); Sink(t); }", ["was overwritten before its previous obligation was consumed"] },
        { "static void P(bool c, int id) { var t = Make(id); if (c) Sink(t); t = Make(id + 1); Sink(t); }", ["was overwritten before its previous obligation was consumed"] },
        { "static void P(int id) { var t = Make(id); Sink(t); t = Make(id + 1); Sink(t); }", [] },
        { "static void P(int id) { var t = Make(id); }", [NeverConsumed] },
        { "static void P(Token t) { }", [NeverConsumed] },
        { "static void P(bool c, int id) { var t = Make(id); while (c) { Sink(t); } }", [MaybeNotConsumed, MaybeConsumedTwice] },
        { "[ConsumesObligation] static void P(Token t) { }", [] },
        // A sink's own parameter passed on twice: the kernel state SinkParameterPassedOn.
        { "[ConsumesObligation] static void P(Token t) { Sink(t); Sink(t); }", [MaybeConsumedTwice] },
        { "[ConsumesObligation] static Token P(Token t) { return t; }", [] },
        { "[ConsumesObligation] static void P(Token t) { var u = t; Sink(u); }", [] },
        { "[ConsumesObligation] static void P(Token t, int id) { t = Make(id); }", [NeverConsumed] },
        // Consumed on one path, then again: the kernel state MaybeConsumed (TransferLaws.ConsumeReportSurvivesMerging).
        { "static void P(bool c, int id) { var t = Make(id); if (c) Sink(t); Sink(t); }", [MaybeConsumedTwice] },
        // The analysis does not relate branch conditions, so `c` and `!c` look independent: both reports are expected.
        { "static void P(bool c, int id) { var t = Make(id); if (c) Sink(t); else { var n = t.Id; } if (!c) Sink(t); }", [MaybeConsumedTwice, MaybeNotConsumed] },
        { "static void P(bool c, int id) { var t = Make(id); if (c) { Sink(t); t = Make(id + 1); } Sink(t); }", [] },
        { "[ConsumesObligation] static void P(bool c, Token t) { if (c) Sink(t); Sink(t); }", [MaybeConsumedTwice] },
        { "static void P(bool c, int id) { var t = Make(id); if (c) _ = t; Sink(t); }", ["was explicitly discarded with `_` without being consumed", MaybeConsumedTwice] },
    };

    [Theory]
    [MemberData(nameof(Reports))]
    public async Task Analyzer_ReportsWhatTheTransferRulesSay(string member, string[] expected)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync(Preamble + member + Postamble, new LinearObligationAnalyzer());

        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        var reported = diags
            .Where(d => d.Id == "VER007")
            .Select(d => d.GetMessage().Split('\n')[0].TrimEnd('\r'))
            .Where(line => line.StartsWith("Linear obligation token `t` (`Token`) ", StringComparison.Ordinal))
            .Select(line => line["Linear obligation token `t` (`Token`) ".Length..].TrimEnd('.'))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal).ToArray(), reported);
    }

    /// <summary>
    /// The worklist used to stop after a fixed 2000 block visits. A long method could hit that before the
    /// analysis reached its exit, and its leak was then silently not reported.
    /// </summary>
    [Fact]
    public async Task LongMethod_StillReachesTheFixedPoint()
    {
        var member = "static void P(bool c, int id) { var t = Make(id); var k = 0;\n" +
                     string.Concat(Enumerable.Repeat("if (c) k++;\n", 1500)) +
                     "}";

        var diags = await AnalyzerTestHarness.AnalyzeAsync(Preamble + member + Postamble, new LinearObligationAnalyzer());

        Assert.DoesNotContain(diags, d => d.Id == "AD0001");
        var leak = Assert.Single(diags, d => d.Id == "VER007");
        Assert.Contains(NeverConsumed, leak.GetMessage());
    }
}
