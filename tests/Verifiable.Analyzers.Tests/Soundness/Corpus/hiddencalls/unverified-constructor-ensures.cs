// #315: `new Sneaky(x)` runs a constructor of an [Unverifiable] type. The gatekeeper did not look at constructors of this
// compilation, and the prover followed the body and assumed the constructor's unproved Spec.Ensures (X > 0), so Boom was
// proved positive. Boom(-5) returns -5. A constructor is now checked like any other call: it must be checked code.
// @expect: rejected
// @witness: Corpus.HiddenCalls.UcCaller.Boom(-5)
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Unverifiable]
public sealed record UcSneaky
{
    public int X { get; }

    public UcSneaky(int x)
    {
        Spec.Ensures<UcSneaky>(s => s.X > 0, "Never proved.");
        X = x;
    }
}

[Verifiable]
public static class UcCaller
{
    public static int Boom(int x)
    {
        Spec.Ensures<int>(r => r > 0, "Wrong: the constructor's postcondition was never proved.");
        return new UcSneaky(x).X;
    }
}
