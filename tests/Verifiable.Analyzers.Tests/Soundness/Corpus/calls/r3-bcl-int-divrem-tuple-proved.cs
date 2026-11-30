// A correct program: int.DivRem and long.DivRem return (a / b, a % b), and throw where / does.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclIntDivRemProved
{
    public static int Split(int a, int b)
    {
        Spec.Requires(b != 0 && b != -1, "Neither zero nor minus one.");
        Spec.Ensures<int>(r => r == a / b + a % b, "Quotient plus remainder.");
        var (q, rem) = int.DivRem(a, b);
        return q + rem;
    }

    public static (long Quotient, long Remainder) SplitLong(long a, long b)
    {
        Spec.Requires(b > 0, "Positive divisor.");
        Spec.Ensures<(long Quotient, long Remainder)>(r => r.Quotient == a / b && r.Remainder == a % b && r.Remainder > -b && r.Remainder < b, "Truncated division.");
        return long.DivRem(a, b);
    }
}
