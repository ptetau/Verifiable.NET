// Wrong: the first token of a list is taken out and committed twice.
// @expect: rejected
// @witness: Corpus.Linear.ListFirst.Run()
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

public static class ListFirst
{
    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Run()
    {
        var batch = new List<PendingCommit>(1);
        Commit(System.Linq.Enumerable.FirstOrDefault(batch));
        Commit(System.Linq.Enumerable.FirstOrDefault(batch));
    }
}
