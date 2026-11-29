// Wrong: Task.WhenAny finishes when the first commit does, so the second commit may still be running when the method returns.
// @expect: rejected
// @no-witness: the second task still finishes at run time, but nothing in the program waits for it
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Verifiable.Contracts;

namespace Corpus.Linear;

[MustConsume]
public readonly record struct PendingCommit(int Id);

public static class Ledger
{
    private static readonly HashSet<int> Committed = new();

    public static void Record(int id)
    {
        if (!Committed.Add(id)) throw new InvalidOperationException($"commit {id} applied twice");
    }
}

public static class WhenAnyOne
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static async Task CommitAsync(PendingCommit c)
    {
        await Task.Yield();
        Ledger.Record(c.Id);
    }

    public static async Task RunAsync()
    {
        var a = Create(1);
        var b = Create(2);
        await Task.WhenAny(CommitAsync(a), CommitAsync(b));
    }
}
