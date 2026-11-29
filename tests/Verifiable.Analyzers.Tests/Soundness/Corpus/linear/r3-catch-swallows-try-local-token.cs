// Wrong: a token made inside the try is still live when Parse throws, and the catch swallows the exception, so the token is never committed.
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

public static class CatchSwallow
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static int Run(string s)
    {
        try
        {
            var p = Create(1);
            var n = int.Parse(s);
            Commit(p);
            return n;
        }
        catch (FormatException)
        {
            return 0;
        }
    }
}
