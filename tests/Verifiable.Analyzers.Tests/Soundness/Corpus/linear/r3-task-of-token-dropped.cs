// Wrong: an async producer's Task<PendingCommit> is discarded, so the token it holds is never consumed.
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

public static class TaskDrop
{
    public static PendingCommit Create(int id) => new(id);

    public static async Task<PendingCommit> CreateAsync()
    {
        await Task.Yield();
        return Create(1);
    }

    public static void Run()
    {
        _ = CreateAsync();
    }
}
