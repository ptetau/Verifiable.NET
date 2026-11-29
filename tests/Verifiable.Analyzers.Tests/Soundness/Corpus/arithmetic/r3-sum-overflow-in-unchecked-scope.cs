// [UncheckedArithmetic] lets + wrap, but not Spec.Sum: it always throws when the total does not fit, so the postcondition
// (which a contract check evaluates) throws for n = 3.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3SumUnchecked.Count(3)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3SumUnchecked
{
    public static int Count(int n)
    {
        Spec.Requires(n >= 0 && n <= 10, "A few terms.");
        Spec.Ensures<int>(r => Spec.Sum(0, n, k => 1_000_000_000) != 0 || r == n, "Trivially true when it does not throw.");
        return n;
    }
}
