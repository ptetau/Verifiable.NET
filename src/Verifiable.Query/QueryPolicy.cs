using Verifiable.Contracts;

namespace Verifiable.Query;

/// <summary>
/// The verified rules for the solver timeout and the exit code. They live apart from <see cref="Program"/>, whose static
/// command tables are not <c>[Verifiable]</c>: a call of a static member of a type runs its static initialization first, so
/// a <c>[Verifiable]</c> member of <see cref="Program"/> could not be relied on (#315).
/// </summary>
[Verifiable]
internal static class QueryPolicy
{
    /// <summary>The requested timeout clamped to 1..600000 milliseconds; below 1 is the default of 5000.</summary>
    internal static QueryTimeoutMs NormalizeTimeoutMs(int requestedMs)
    {
        if (requestedMs < 1) return QueryTimeoutMs.From(5000);
        if (requestedMs > 600_000) return QueryTimeoutMs.From(600_000);
        return QueryTimeoutMs.From(requestedMs);
    }

    /// <summary>The process exit code for <paramref name="status"/>: 0 proved, 1 refuted, 2 undecided, 3 input error, 4 tool missing.</summary>
    internal static int ResolveExitCode(QueryOutcomeStatus status)
    {
        Spec.Ensures<int>(
            result => result >= 0 && result <= 4,
            "verifiable-query exit codes must be in 0..4.");

        if (status == QueryOutcomeStatus.Proved) return 0;
        if (status == QueryOutcomeStatus.Refuted) return 1;
        if (status == QueryOutcomeStatus.Inconclusive) return 2;
        if (status == QueryOutcomeStatus.Error) return 3;
        if (status == QueryOutcomeStatus.Z3NotFound) return 4;
        return 3;
    }
}
