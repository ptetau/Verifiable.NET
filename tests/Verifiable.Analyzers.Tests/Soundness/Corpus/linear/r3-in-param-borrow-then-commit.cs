// Wrong: a helper that only borrows the token (in) commits it, and the caller, which still owns it, commits it again.
// @expect: rejected
// @witness: Corpus.Linear.InBorrow.Run()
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

public static class InBorrow
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Inspect(in PendingCommit c) => Commit(c);

    public static void Run()
    {
        var p = Create(1);
        Inspect(in p);
        Commit(p);
    }
}
