// Wrong: a recursive local function commits the captured token on every level of the recursion.
// @expect: rejected
// @witness: Corpus.Linear.RecursiveLocal.Run()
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

public static class RecursiveLocal
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Run()
    {
        var p = Create(1);
        Finish(1);

        void Finish(int n)
        {
            Commit(p);
            if (n > 0)
            {
                Finish(n - 1);
            }
        }
    }
}
