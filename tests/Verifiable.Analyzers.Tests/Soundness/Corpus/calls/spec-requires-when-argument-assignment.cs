// #266 re-review: an assignment inside Spec.RequiresWhen's condition. The compiler removes the call with its arguments.
// The corpus runner checks contracts at run time, which runs the argument; a build without VERIFIABLE_RUNTIME_CHECKS removes
// the call. The offending call names Spec through an alias, which the runner does not rewrite, so the run builds it as
// such a build does.
// @expect: rejected
// @witness: Corpus.Calls.SpecRequiresWhenAssignment.ReqWhen(3)
using Verifiable.Contracts;
using AsBuilt = Verifiable.Contracts.Spec;

namespace Corpus.Calls;

[Verifiable]
public static class SpecRequiresWhenAssignment
{
    public static int ReqWhen(int x)
    {
        AsBuilt.RequiresWhen((x = 5) == 5, x == 5, "Assigns x.");
        Spec.Ensures<int>(r => r == 5, "Wrong: the RequiresWhen is removed, so x is what the caller passed.");
        return x;
    }
}
