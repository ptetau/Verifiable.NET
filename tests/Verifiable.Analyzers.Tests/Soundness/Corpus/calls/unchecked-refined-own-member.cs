// #250 (the review of #254, s05): every member of a [Refined<T>] type was trusted as generated code, also a member the
// project wrote in its own part and marked [Unverifiable]. One was proved; reading Twice throws. Only the members the
// generator writes are trusted now.
// @expect: rejected
// @witness: Corpus.Calls.UroApp.One(Corpus.Calls.UroPos.From(3))
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Refined<int>("positive")]
public readonly partial record struct UroPos
{
    public static bool IsValid(int v) => v > 0;

    public int Twice
    {
        [Unverifiable]
        get => throw new InvalidOperationException("Twice");
    }
}

[Verifiable]
public static class UroApp
{
    public static int One(UroPos p)
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: Twice throws.");
        var k = p.Twice;
        return 1;
    }
}
