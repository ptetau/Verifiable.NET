// Wrong: an unconstrained generic method called with T = object keeps the boxed token, so it is committed twice.
// @expect: rejected
// @witness: Corpus.Linear.GenericObject.Run()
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

public static class GenericObject
{
    private static object? kept;

    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static void Keep<T>(T value) => kept = value;

    public static void Run()
    {
        var p = Create(1);
        Keep<object>(p);
        Commit(p);
        if (kept is not null)
        {
            Commit((PendingCommit)kept);
        }
    }
}
