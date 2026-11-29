// Wrong: a method taking an interface keeps the boxed token, and the kept copy is committed after the original.
// @expect: rejected
// @witness: Corpus.Linear.InterfaceCopy.Run()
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

public static class InterfaceCopy
{
    private static object? kept;

    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Keep(IEquatable<PendingCommit> value) => kept = value;

    public static void Run()
    {
        var p = Create(1);
        Keep(p);
        Commit(p);
        if (kept is not null)
        {
            Commit((PendingCommit)kept);
        }
    }
}
