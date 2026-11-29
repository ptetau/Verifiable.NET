// Wrong: the token sits in a tuple inside a tuple, and the whole value is thrown away.
// @expect: rejected
// @no-witness: a leaked token has no run-time symptom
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

public static class NestedTupleDrop
{
    public static PendingCommit Create(int id) => new(id);

    public static ((PendingCommit, int), int) Make() => ((Create(1), 1), 2);

    public static void Run()
    {
        _ = Make();
    }
}
