// Look-alike of r3-unsat-requires-only-void: the same task rules, but the precondition asks for an open task, which
// exists (Done = false, CompletedBy = 0), so nothing is reported.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record R3SatTask(bool Done, int CompletedBy)
{
    [Invariant("A task someone completed is done.", Clause = "T1")]
    public bool CompletedMeansDone => CompletedBy == 0 || Done;

    [Invariant("No one completes a task that is done.", Clause = "T2")]
    public bool DoneIsNotCompleted => !Done || CompletedBy == 0;
}

public sealed record R3SatPerson(int Id)
{
    [Invariant("People have positive IDs.", Clause = "P1")]
    public bool HasId => Id > 0;
}

[Verifiable]
public static class R3SatRequiresOnly
{
    public static void Assign(R3SatTask task, R3SatPerson who)
    {
        Spec.Requires(task.CompletedBy == 0 && !task.Done, "Only open tasks are assigned.", clause: "C1");
    }

    public static int Open(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "A small count.", clause: "C2");
        return n;
    }
}
