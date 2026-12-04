namespace Verifiable.Core;

/// <summary>
/// What is known about a <c>[MustConsume]</c> token at one point in a method.
/// </summary>
/// <remarks>
/// Each state answers two questions about the paths that reach the point: is the token still live on some
/// path, and may it already have been consumed on some path. The second answer is what lets <c>VER007</c>
/// report a consumption after a branch that consumed the token on only one side.
/// </remarks>
[Verifiable]
internal enum ObligationState
{
    /// <summary>The token has been consumed on every path reaching this point.</summary>
    Consumed = 0,

    /// <summary>The token is live on every path reaching this point, and consumed on none.</summary>
    Live = 1,

    /// <summary>The token is live on at least one path reaching this point, and consumed on none (on the others it does not exist yet).</summary>
    MaybeLive = 2,

    /// <summary>The token is a parameter of a sink method, which may hold it, and has not been passed on.</summary>
    SinkParameter = 3,

    /// <summary>The token is live on at least one path reaching this point, and already consumed on another.</summary>
    MaybeConsumed = 4,

    /// <summary>The token is a parameter of a sink method that has already been passed on on some path reaching this point.</summary>
    SinkParameterPassedOn = 5
}

/// <summary>
/// The join used by the <c>VER007</c> data-flow analysis when two control-flow paths meet.
/// </summary>
/// <remarks>
/// Soundness rests on three facts, all proved: a token that may still be live on either incoming path is
/// still flagged after the merge, a token that may already have been consumed on either incoming path is
/// still marked so after the merge, and the join is a semilattice (see <c>Proofs/LatticeLaws.cs</c>), so the
/// worklist reaches the same fixed point whatever order blocks are visited in.
/// </remarks>
internal static class ObligationLattice
{
    /// <summary>Whether a token in this state still has to be consumed.</summary>
    internal static bool IsOutstanding(ObligationState state) =>
        state == ObligationState.Live || state == ObligationState.MaybeLive || state == ObligationState.MaybeConsumed;

    /// <summary>Whether this state is a sink method's own parameter, which is never reported as leaked.</summary>
    internal static bool IsSinkParameter(ObligationState state) =>
        state == ObligationState.SinkParameter || state == ObligationState.SinkParameterPassedOn;

    /// <summary>Whether the token may already have been consumed on some path reaching this point.</summary>
    internal static bool ConsumedOnSomePath(ObligationState state) =>
        state == ObligationState.Consumed || state == ObligationState.MaybeConsumed || state == ObligationState.SinkParameterPassedOn;

    /// <summary>Merges the states of one token arriving from two paths.</summary>
    internal static ObligationState Join(ObligationState a, ObligationState b)
    {
        Spec.Ensures<ObligationState>(
            r => Spec.Implies(
                (IsOutstanding(a) || IsOutstanding(b)) && !IsSinkParameter(a) && !IsSinkParameter(b),
                IsOutstanding(r)),
            "A token that may be live on either incoming path is still flagged after the paths merge.");
        Spec.Ensures<ObligationState>(
            r => (r == ObligationState.Consumed) == (a == ObligationState.Consumed && b == ObligationState.Consumed),
            "A token counts as consumed after a merge only if it was consumed on both paths.");
        Spec.Ensures<ObligationState>(
            r => ConsumedOnSomePath(r) == (ConsumedOnSomePath(a) || ConsumedOnSomePath(b)),
            "A token that may already have been consumed on either incoming path is still marked so after the paths merge, and no merge invents a consumption.");
        Spec.Ensures<ObligationState>(
            r => IsSinkParameter(r) == (IsSinkParameter(a) || IsSinkParameter(b)),
            "A sink method's own parameter stays one after a merge, and no merge makes one.");

        Spec.Ensures<ObligationState>(
            r => Spec.Implies(a == b, r == a),
            "Exact table: equal states merge to themselves.");
        Spec.Ensures<ObligationState>(
            r => Spec.Implies(
                a != b && (IsSinkParameter(a) || IsSinkParameter(b)),
                r == (ConsumedOnSomePath(a) || ConsumedOnSomePath(b) ? ObligationState.SinkParameterPassedOn : ObligationState.SinkParameter)),
            "Exact table: different states, one a sink parameter, merge to a sink parameter, passed on if either was.");
        Spec.Ensures<ObligationState>(
            r => Spec.Implies(
                a != b && !IsSinkParameter(a) && !IsSinkParameter(b),
                r == (ConsumedOnSomePath(a) || ConsumedOnSomePath(b) ? ObligationState.MaybeConsumed : ObligationState.MaybeLive)),
            "Exact table: different states, neither a sink parameter, merge to MaybeConsumed if either was consumed on some path, else MaybeLive.");

        return JoinCore(a, b);
    }

    /// <summary>The join itself, kept as a single expression so lemmas can reason about it directly.</summary>
    internal static ObligationState JoinCore(ObligationState a, ObligationState b) =>
        a == b
            ? a
            : (IsSinkParameter(a) || IsSinkParameter(b)
                ? (ConsumedOnSomePath(a) || ConsumedOnSomePath(b) ? ObligationState.SinkParameterPassedOn : ObligationState.SinkParameter)
                : (ConsumedOnSomePath(a) || ConsumedOnSomePath(b) ? ObligationState.MaybeConsumed : ObligationState.MaybeLive));

    /// <summary>Merges a token tracked on one path with a path where it is not tracked at all.</summary>
    internal static ObligationState JoinWithUntracked(ObligationState present)
    {
        Spec.Ensures<ObligationState>(
            r => (r == ObligationState.Consumed) == (present == ObligationState.Consumed),
            "Merging with a path that never created the token cannot consume it or invent a consumption.");
        Spec.Ensures<ObligationState>(
            r => ConsumedOnSomePath(r) == ConsumedOnSomePath(present),
            "Merging with a path that never created the token neither hides nor invents an earlier consumption.");
        Spec.Ensures<ObligationState>(
            r => Spec.Implies(IsOutstanding(present), IsOutstanding(r) && r != ObligationState.Live),
            "A live token merged with a path that never created it is at most maybe-live, and still flagged.");

        Spec.Ensures<ObligationState>(
            r => Spec.Implies(present == ObligationState.Live, r == ObligationState.MaybeLive),
            "Exact table: Live becomes MaybeLive.");
        Spec.Ensures<ObligationState>(
            r => Spec.Implies(present != ObligationState.Live, r == present),
            "Exact table: every other state is unchanged.");

        return JoinWithUntrackedCore(present);
    }

    /// <summary>The merge with an untracked path, kept as a single expression so lemmas can reason about it directly.</summary>
    internal static ObligationState JoinWithUntrackedCore(ObligationState present) =>
        present == ObligationState.Live ? ObligationState.MaybeLive : present;
}
