// Wrong: a conditional makes a token on either branch only to read its Id, and the token is dropped.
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

public static class CondTemp
{
    public static PendingCommit Create(int id) => new(id);

    public static int Run(bool c) => (c ? Create(1) : Create(2)).Id;
}
