// The term of Spec.Sum writes `last`, so after the sum last is 2 and the method returns 3 + 2 = 5, not 3.
// A lambda that writes is rejected: its writes would be lost in the formula.
// @expect: rejected
// @witness: Corpus.Calls.R3SumWrites.Run()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class R3SumWrites
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 3, "0 + 1 + 2.");
        var last = 0;
        var total = Spec.Sum(0, 3, k => last = k);
        return total + last;
    }
}
