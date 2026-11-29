// Wrong: a property makes a new token on every read; reading its Id drops that token.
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

public static class FreshProp
{
    public static PendingCommit Fresh => new(1);

    public static int Run() => Fresh.Id;
}
