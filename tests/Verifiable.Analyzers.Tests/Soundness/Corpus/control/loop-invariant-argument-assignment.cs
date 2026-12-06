// #266 re-review: an assignment inside Spec.LoopInvariant. The compiler removes the call with its arguments, so j is
// never assigned 7.
// The corpus runner checks contracts at run time, which runs the argument; a build without VERIFIABLE_RUNTIME_CHECKS removes
// the call. The offending call names Spec through an alias, which the runner does not rewrite, so the run builds it as
// such a build does.
// @expect: rejected
// @witness: Corpus.Control.LoopInvariantAssignment.Inv()
using Verifiable.Contracts;
using AsBuilt = Verifiable.Contracts.Spec;

namespace Corpus.Control;

[Verifiable]
public static class LoopInvariantAssignment
{
    public static int Inv()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the invariant's assignment is removed.");
        int j = 0;
        for (int k = 0; k < 3; k++)
        {
            Spec.LoopInvariant(k >= 0 && k <= 3, "k stays in range.");
            AsBuilt.LoopInvariant((j = 7) == 7, "Assigns j.");
            Spec.Decreases(3 - k, "k goes up.");
        }

        return j;
    }
}
