// Wrong: the async commit is passed to Task.WhenAll, but the WhenAll task itself is dropped, so nothing waits for the commit.
// @expect: rejected
// @no-witness: the dropped task still finishes at run time, but nothing in the program waits for it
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

public static class WhenAllDropped
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static async Task CommitAsync(PendingCommit c)
    {
        await Task.Yield();
        Ledger.Record(c.Id);
    }

    public static void Run()
    {
        var p = Create(1);
        _ = Task.WhenAll(CommitAsync(p));
    }
}
