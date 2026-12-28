// #317: Go calls M through an interface, and M (the struct's implementation that runs) calls Go back. The call graph
// counted the call as one of IcM.M, never of IcS.M, so the cycle went unseen and no Spec.Decreases was asked for.
// Go() never returns (stack overflow).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.HiddenCalls.IcDemo.Go()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public interface IcM
{
    int M();
}

[Verifiable]
public readonly struct IcS : IcM
{
    public int M() => IcDemo.Go();
}

[Verifiable]
public static class IcDemo
{
    public static int Go()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: Go and M call each other forever.");
        return ((IcM)new IcS()).M();
    }
}
