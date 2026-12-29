// #315: a call through an interface runs the struct's own M, which is [Unverifiable]. The gatekeeper saw only
// the interface's member, and the prover trusted any member written in this compilation. Go() throws DivideByZeroException.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.HiddenCalls.UitDemo.Go()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public interface UitM
{
    int M();
}

[Verifiable]
public readonly struct UitS : UitM
{
    [Unverifiable]
    public int M()
    {
        int z = 0;
        return 1 / z;
    }
}

[Verifiable]
public static class UitDemo
{
    public static int Go()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: M divides by zero.");
        return ((UitM)new UitS()).M();
    }
}
