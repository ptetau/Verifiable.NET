// The predicate of Spec.ForAll writes `last`, so after the ForAll last is 2, not 0.
// Before, the write was lost in the formula and the false postcondition was proved.
// @expect: rejected
// @witness: Corpus.Calls.R3ForAllWrites.Run()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3ForAllWrites
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 0, "last is never set.");
        var last = 0;
        var ok = Spec.ForAll(0, 3, k => (last = k) >= 0);
        return ok ? last : -1;
    }
}
