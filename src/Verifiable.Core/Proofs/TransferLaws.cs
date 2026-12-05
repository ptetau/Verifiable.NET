namespace Verifiable.Core.Proofs;

/// <summary>
/// Lemmas about the <c>VER007</c> transfer rules in <see cref="LinearTransfer"/>. Each method's postcondition
/// says "this law always holds"; Z3 checks it for every combination of states when the project builds.
/// </summary>
/// <remarks>
/// <para>
/// The order is the one the join defines: <c>a ≤ b</c> exactly when <c>JoinCore(a, b) == b</c>. It is the
/// product of two orders: "is it live" (Consumed and Live at the bottom, then MaybeLive, then a sink
/// parameter) and "may it already have been consumed" (no, then yes). Live sits at the bottom, Consumed above
/// nothing but itself, MaybeConsumed above Consumed, Live and MaybeLive, and SinkParameterPassedOn at the top.
/// </para>
/// <para>
/// Monotone and distributive transfer rules, together with the semilattice laws in <see cref="LatticeLaws"/>,
/// mean the worklist reaches the same fixed point in any visiting order, and that fixed point is exactly the
/// merge of what each path alone would give. Reading a token and the exit check leave the state unchanged,
/// so they are monotone trivially.
/// </para>
/// <para>
/// The rank lemmas bound the work: a merge that changes a state raises its rank, and a rank is at most 3.
/// So a block's incoming state changes at most once per new token plus three times per token, which is the
/// budget the analyzer gives its worklist.
/// </para>
/// </remarks>
internal static class TransferLaws
{
    private static bool Below(ObligationState a, ObligationState b) => ObligationLattice.JoinCore(a, b) == b;

    private static int Rank(ObligationState s) =>
        (ObligationLattice.IsSinkParameter(s) ? 2 : (s == ObligationState.MaybeLive || s == ObligationState.MaybeConsumed ? 1 : 0)) +
        (ObligationLattice.ConsumedOnSomePath(s) ? 1 : 0);

    internal static bool ConsumeIsMonotone(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Consuming a token that is live on more paths never gives a state below consuming it on fewer.");
        return !Below(a, b) || Below(LinearTransfer.Consume(a), LinearTransfer.Consume(b));
    }

    internal static bool DiscardIsMonotone(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Discarding a token that is live on more paths never gives a state below discarding it on fewer.");
        return !Below(a, b) || Below(LinearTransfer.Discard(a), LinearTransfer.Discard(b));
    }

    internal static bool OverwriteIsMonotone(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Overwriting a variable gives the same state whatever it held, so it is monotone.");
        return !Below(a, b) || Below(LinearTransfer.Overwrite(a), LinearTransfer.Overwrite(b));
    }

    internal static bool ConsumeDistributesOverJoin(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Consuming after two paths merge gives the same state as consuming on each path and then merging.");
        return LinearTransfer.Consume(ObligationLattice.JoinCore(a, b)) ==
               ObligationLattice.JoinCore(LinearTransfer.Consume(a), LinearTransfer.Consume(b));
    }

    internal static bool DiscardDistributesOverJoin(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Discarding after two paths merge gives the same state as discarding on each path and then merging.");
        return LinearTransfer.Discard(ObligationLattice.JoinCore(a, b)) ==
               ObligationLattice.JoinCore(LinearTransfer.Discard(a), LinearTransfer.Discard(b));
    }

    internal static bool OverwriteDistributesOverJoin(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Overwriting after two paths merge gives the same state as overwriting on each path and then merging.");
        return LinearTransfer.Overwrite(ObligationLattice.JoinCore(a, b)) ==
               ObligationLattice.JoinCore(LinearTransfer.Overwrite(a), LinearTransfer.Overwrite(b));
    }

    internal static bool ExitReportSurvivesMerging(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "A token reported at exit on fewer paths is still reported on more paths, unless it becomes a sink parameter.");
        return !(Below(a, b) && !ObligationLattice.IsSinkParameter(b) && LinearTransfer.ExitEvent(a) != TransferEvent.Ok) ||
               LinearTransfer.ExitEvent(b) != TransferEvent.Ok;
    }

    internal static bool OverwriteReportSurvivesMerging(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "An overwrite that leaks on fewer paths still leaks on more paths, unless the token becomes a sink parameter.");
        return !(Below(a, b) && !ObligationLattice.IsSinkParameter(b) && LinearTransfer.OverwriteEvent(a) != TransferEvent.Ok) ||
               LinearTransfer.OverwriteEvent(b) != TransferEvent.Ok;
    }

    internal static bool ConsumeReportSurvivesMerging(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "A consumption reported on fewer paths is still reported once more paths merge in, so a second consumption after a partial one is never missed.");
        return !(Below(a, b) && LinearTransfer.ConsumeEvent(a) != TransferEvent.Ok) ||
               LinearTransfer.ConsumeEvent(b) != TransferEvent.Ok;
    }

    internal static bool SecondConsumptionIsAlwaysReported(ObligationState s)
    {
        Spec.Ensures<bool>(r => r, "Consuming a token, on every path or only on some, and then consuming it again is always reported, a sink method's own parameter included.");
        return LinearTransfer.ConsumeEvent(LinearTransfer.Consume(s)) != TransferEvent.Ok &&
               LinearTransfer.ConsumeEvent(ObligationLattice.JoinCore(s, LinearTransfer.Consume(s))) != TransferEvent.Ok &&
               LinearTransfer.ConsumeEvent(LinearTransfer.Discard(s)) != TransferEvent.Ok;
    }

    internal static bool ANewTokenIsNotConsumed(ObligationState s)
    {
        Spec.Ensures<bool>(r => r, "A variable given a new token can consume it once without a report, whatever it held before.");
        return LinearTransfer.ConsumeEvent(LinearTransfer.Overwrite(s)) == TransferEvent.Ok;
    }

    internal static bool UntrackedPathHidesNoConsumption(ObligationState s)
    {
        Spec.Ensures<bool>(r => r, "Merging with a path that never created the token neither hides an earlier consumption nor invents one.");
        return LinearTransfer.ConsumeEvent(ObligationLattice.JoinWithUntrackedCore(s)) == LinearTransfer.ConsumeEvent(s);
    }

    internal static bool JoinWithUntrackedIsMonotone(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Merging with an untracked path keeps the order of states, and never lowers a state.");
        return Below(a, ObligationLattice.JoinWithUntrackedCore(a)) &&
               (!Below(a, b) || Below(ObligationLattice.JoinWithUntrackedCore(a), ObligationLattice.JoinWithUntrackedCore(b)));
    }

    internal static bool JoinWithUntrackedCommutesWithJoin(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Merging three paths, one of which never created the token, gives the same state in either order.");
        return ObligationLattice.JoinCore(ObligationLattice.JoinWithUntrackedCore(a), b) ==
               ObligationLattice.JoinWithUntrackedCore(ObligationLattice.JoinCore(a, b));
    }

    internal static bool JoinThatChangesAStateRaisesItsRank(ObligationState a, ObligationState b)
    {
        Spec.Ensures<bool>(r => r, "Merging in another path either leaves a state alone or moves it strictly up, so the worklist cannot cycle.");
        var j = ObligationLattice.JoinCore(a, b);
        var u = ObligationLattice.JoinWithUntrackedCore(a);
        return (j == a || Rank(j) > Rank(a)) && (u == a || Rank(u) > Rank(a));
    }

    internal static bool RankIsBounded(ObligationState a)
    {
        Spec.Ensures<bool>(r => r, "A state can rise at most three times, so the worklist always finishes.");
        return Rank(a) >= 0 && Rank(a) <= 3;
    }
}
