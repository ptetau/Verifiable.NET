// #266 re-review: an assignment inside Spec.Requires. The compiler removes the call with its arguments; the model ran
// the assignment, so it proved the parameter was overwritten.
// The corpus runner checks contracts at run time, which runs the argument; a build without VERIFIABLE_RUNTIME_CHECKS removes
// the call. The offending call names Spec through an alias, which the runner does not rewrite, so the run builds it as
// such a build does.
// @expect: rejected
// @witness: Corpus.Calls.SpecRequiresAssignment.Req(5)
using Verifiable.Contracts;
using AsBuilt = Verifiable.Contracts.Spec;

namespace Corpus.Calls;

[Verifiable]
public static class SpecRequiresAssignment
{
    public static int Req(int x)
    {
        AsBuilt.Requires((x = 1) == 1, "Always true, and assigns x.");
        Spec.Ensures<int>(r => r == 1, "Wrong: the Requires is removed, so x is what the caller passed.");
        return x;
    }
}
