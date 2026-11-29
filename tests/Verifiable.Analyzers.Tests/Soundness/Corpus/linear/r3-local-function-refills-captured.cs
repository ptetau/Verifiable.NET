// Wrong: the caller commits the token, then a local function commits the same token again and leaves a new one in its place.
// @expect: rejected
// @witness: Corpus.Linear.Refill.Run()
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

public static class Refill
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Run()
    {
        var p = Create(1);
        Commit(p);
        Swap();

        void Swap()
        {
            Commit(p);
            p = Create(2);
        }
    }
}
