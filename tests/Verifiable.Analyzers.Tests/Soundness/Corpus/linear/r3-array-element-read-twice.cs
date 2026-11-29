// Wrong: an element of a token array is read and committed twice.
// @expect: rejected
// @witness: Corpus.Linear.ArrayElement.Run()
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

public static class ArrayElement
{
    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Run()
    {
        var batch = new PendingCommit[1];
        Commit(batch[0]);
        Commit(batch[0]);
    }
}
