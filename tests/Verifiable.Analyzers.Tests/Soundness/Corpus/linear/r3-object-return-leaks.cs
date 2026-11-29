// Wrong: a method returns its token as object, so the caller cannot see it must be consumed, and drops it.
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

public static class ObjectReturn
{
    public static PendingCommit Create(int id) => new(id);

    public static object Make() => Create(1);

    public static bool Run() => Make() is null;
}
