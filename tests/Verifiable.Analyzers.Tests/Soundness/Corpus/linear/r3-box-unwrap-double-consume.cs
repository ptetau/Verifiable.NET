// Wrong: a generic box hands out the same token on every Unwrap, and both are committed.
// @expect: rejected
// @witness: Corpus.Linear.BoxUnwrap.Run()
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

public sealed class Box<T>
{
    private readonly T value;

    public Box(T value) => this.value = value;

    public T Unwrap() => value;
}

public static class BoxUnwrap
{
    public static PendingCommit Create(int id) => new(id);

    [ConsumesObligation]
    public static void Commit(PendingCommit c) => Ledger.Record(c.Id);

    public static Box<PendingCommit> Wrap() => new Box<PendingCommit>(Create(1));

    public static void Run()
    {
        var b = Wrap();
        Commit(b.Unwrap());
        Commit(b.Unwrap());
    }
}
