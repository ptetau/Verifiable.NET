// A record whose own invariants clash (Start < End and End < Start): no value exists, so every proof that assumes one
// passes for nothing, even before any method uses the type.
// @expect: rejected
// @no-witness: no value of the type can exist, so there is nothing to run; the rules themselves are the bug (VER105 at the type)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record R3UnsatWindow(int Start, int End)
{
    [Invariant("A window starts before it ends.", Clause = "W1")]
    public bool Ordered => Start < End;

    [Invariant("Typo: should have been End - Start <= 60.", Clause = "W2")]
    public bool Short => End < Start;
}

[Verifiable]
public static class R3UnsatTypeInvariants
{
    public static int Length(int start, int end)
    {
        Spec.Requires(start >= 0 && start <= end && end <= 1000, "A window within the day.");
        Spec.Ensures<int>(r => r >= 0, "Lengths are never negative.");
        return end - start;
    }
}
