// Wrong: a fresh token is passed to a generic method that is not a sink, in a return statement, and is lost there.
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

public static class ReturnThrough
{
    public static PendingCommit Create(int id) => new(id);

    public static int Ignore<T>(T value) => 0;

    public static int Run() => Ignore(Create(1));
}
