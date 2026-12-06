// #250 (the review of #254, s02): a record's ToString is written by the compiler, and it calls PrintMembers, which
// appends each property's value with its own ToString. Q's ToString is hand-written and was not checked, but P.ToString
// was trusted as the compiler's, so One was proved. It throws InvalidOperationException. A member the compiler wrote is
// now relied on only when every member it calls can be.
// @expect: rejected
// @witness: Corpus.Calls.UrtApp.One(new Corpus.Calls.UrtP(new Corpus.Calls.UrtQ(1)))
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

public sealed record UrtQ(int V)
{
    public override string ToString() => throw new InvalidOperationException("UrtQ.ToString");
}

[Verifiable]
public sealed record UrtP(UrtQ Q);

[Verifiable]
public static class UrtApp
{
    public static int One(UrtP p)
    {
        Spec.Requires(p is not null, "A value.");
        Spec.Ensures<int>(r => r == 1, "Wrong: P.ToString calls Q.ToString, which throws.");
        var s = p.ToString();
        return 1;
    }
}
