// Wrong: an awaited token is used only to read its Id and is then dropped.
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

public static class AwaitTemp
{
    public static PendingCommit Create(int id) => new(id);

    public static async Task<PendingCommit> CreateAsync()
    {
        await Task.Yield();
        return Create(1);
    }

    public static async Task<int> RunAsync() => (await CreateAsync()).Id;
}
