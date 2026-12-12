// #315 (variant): the constructor of an [Unverifiable] type calls an [Unverifiable] helper. The prover followed the
// constructor body and assumed the helper's unproved Spec.Ensures (r > 0), though the helper returns its argument.
// Boom(-5) returns -5.
// @expect: rejected
// @witness: Corpus.HiddenCalls.UchCaller.Boom(-5)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Unverifiable]
public static class UchHelper
{
    public static int Bomb(int x)
    {
        Spec.Ensures<int>(r => r > 0, "Never proved.");
        return x;
    }
}

[Unverifiable]
public sealed record UchSneaky
{
    public int X { get; }

    public UchSneaky(int x)
    {
        X = UchHelper.Bomb(x);
    }
}

[Verifiable]
public static class UchCaller
{
    public static int Boom(int x)
    {
        Spec.Ensures<int>(r => r > 0, "Wrong: Bomb's postcondition was never proved.");
        return new UchSneaky(x).X;
    }
}
