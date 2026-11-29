// Wrong: the token is wrapped in a Result and the Result is thrown away, so the token is never consumed.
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

public static class ResultDrop
{
    public static PendingCommit Create(int id) => new(id);

    public static Result<PendingCommit, string> WrapResult() => Result<PendingCommit, string>.Ok(Create(1));

    public static void Run()
    {
        _ = WrapResult();
    }
}
