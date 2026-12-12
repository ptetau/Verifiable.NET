// #317: Go calls M through a cast to the base record, which runs the derived record's override, and that calls Go back.
// The call graph counted the call as one of the abstract BrcBase.M, so the cycle went unseen. Go() never returns.
// @expect: rejected
// @witness: Corpus.HiddenCalls.BrcDemo.Go()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public abstract record BrcBase
{
    public abstract int M();
}

[Verifiable]
public sealed record BrcDerived : BrcBase
{
    public override int M() => BrcDemo.Go();
}

[Verifiable]
public static class BrcDemo
{
    public static int Go()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: Go and M call each other forever.");
        return ((BrcBase)new BrcDerived()).M();
    }
}
