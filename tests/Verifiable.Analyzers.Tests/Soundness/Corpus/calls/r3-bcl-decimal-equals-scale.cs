// decimal.Equals compares the value: 1.0m equals 1.00m, although their text differs.
// @expect: rejected
// @witness: Corpus.Calls.BclDecimalEqualsScale.Run(1.0m, 1.00m)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclDecimalEqualsScale
{
    public static bool Run(decimal a, decimal b)
    {
        Spec.Requires(a == 1.0m && b == 1.00m, "Same value, different scale.");
        Spec.Ensures<bool>(r => !r, "Claims the scale matters.");
        return a.Equals(b);
    }
}
