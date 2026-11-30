// A correct program: Math.DivRem(a, b, out var rem) binds rem to a % b and returns a / b, for int and long.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclDivRemOutProved
{
    public static (int Q, int R) RunInt(int a, int b)
    {
        Spec.Requires(b != 0 && !(a == int.MinValue && b == -1), "Defined division.");
        Spec.Ensures<(int Q, int R)>(r => r.Q == a / b && r.R == a % b, "Quotient and out remainder match / and %.");
        var q = Math.DivRem(a, b, out var rem);
        return (q, rem);
    }

    public static (long Q, long R) RunLong(long a, long b)
    {
        Spec.Requires(b != 0 && !(a == long.MinValue && b == -1), "Defined division.");
        Spec.Ensures<(long Q, long R)>(r => r.Q == a / b && r.R == a % b, "Quotient and out remainder match / and %.");
        var q = Math.DivRem(a, b, out var rem);
        return (q, rem);
    }
}
