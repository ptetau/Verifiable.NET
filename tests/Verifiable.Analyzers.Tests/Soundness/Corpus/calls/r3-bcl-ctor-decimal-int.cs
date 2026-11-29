// new decimal(n) is n, but an unmodelled framework constructor was lowered as a default value (0).
// @expect: rejected
// @witness: Corpus.Calls.BclCtorDecimalInt.Make(1)
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorDecimalInt
{
    public static decimal Make(int n)
    {
        Spec.Requires(n >= 1 && n <= 10, "A small positive number.");
        Spec.Ensures<decimal>(r => r == 0m, "Claims zero.");
        return new decimal(n);
    }
}
