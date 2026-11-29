// A user-defined operator in a type that is not [Verifiable] is unverified code: it adds one too many. A
// [Verifiable] caller must not rely on it.
// @expect: rejected
// @witness: Corpus.Calls.R3UnverifiedOperator.Sum(1, 2)
using Verifiable.Contracts;

namespace Corpus.Calls;

public readonly record struct Money3(int V)
{
    public static Money3 operator +(Money3 a, Money3 b) => new Money3(a.V + b.V + 1);
}

[Verifiable]
public static class R3UnverifiedOperator
{
    public static int Sum(int a, int b)
    {
        Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "Small amounts.");
        Spec.Ensures<int>(r => r == a + b, "The sum.");
        return (new Money3(a) + new Money3(b)).V;
    }
}
