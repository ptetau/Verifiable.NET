// "A task someone completed is done" and "no one completes a done task" together mean no task is ever completed, so
// Complete's precondition can never be met: the method can never be called, and anything about it would "prove".
// It has nothing else to prove, which used to skip the check.
// @expect: rejected
// @no-witness: no input meets the precondition, so no run can reach the method; the contract itself is the bug (VER105)
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record R3UnsatTask(bool Done, int CompletedBy)
{
    [Invariant("A task someone completed is done.", Clause = "T1")]
    public bool CompletedMeansDone => CompletedBy == 0 || Done;

    [Invariant("No one completes a task that is done.", Clause = "T2")]
    public bool DoneIsNotCompleted => !Done || CompletedBy == 0;
}

public sealed record R3UnsatPerson(int Id)
{
    [Invariant("People have positive IDs.", Clause = "P1")]
    public bool HasId => Id > 0;
}

[Verifiable]
public static class R3UnsatRequiresOnly
{
    public static void Complete(R3UnsatTask task, R3UnsatPerson who)
    {
        Spec.Requires(task.CompletedBy == who.Id, "Only the person who completed the task signs it off.", clause: "C1");
    }
}
