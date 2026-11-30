// int.DivRem(int.MinValue, -1) throws OverflowException, as int.MinValue / -1 does.
// @expect: rejected
// @witness: Corpus.Calls.BclIntDivRemMinusOne.Run(int.MinValue, -1)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclIntDivRemMinusOne
{
    public static int Run(int x, int y)
    {
        Spec.Requires(y != 0, "No division by zero.");
        Spec.Ensures<int>(r => r * y <= x || r * y > x, "Trivially true.");
        var (q, _) = int.DivRem(x, y);
        return q;
    }
}
