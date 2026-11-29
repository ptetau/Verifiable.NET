// Mutual recursion via user-defined operators or static property getters without Spec.Decreases must be rejected.
// @expect: rejected
// @witness: Corpus.Control.OperatorPropertyRecursion.CallMutualOps(new Corpus.Control.RecOpA(1), new Corpus.Control.RecOpA(2))
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public readonly record struct RecOpA(int X)
{
    public static int operator +(RecOpA a, RecOpA b)
    {
        Spec.Ensures<int>(r => r == 42, "Mutual operator recursion.");
        return a.X <= 0 ? 0 : (new RecOpA(a.X - 1) - b);
    }

    public static int operator -(RecOpA a, RecOpA b)
    {
        Spec.Ensures<int>(r => r == 42, "Mutual operator recursion.");
        return a.X <= 0 ? 0 : (new RecOpA(a.X - 1) + b);
    }
}

[Verifiable]
public static class OperatorPropertyRecursion
{
    public static int CallMutualOps(RecOpA a, RecOpA b)
    {
        Spec.Ensures<int>(r => r == 42, "Proves 42 via infinite recursion.");
        return a + b;
    }

    public static int InfProp
    {
        get
        {
            Spec.Ensures<int>(r => r == 42, "Self-recursive property.");
            return InfProp;
        }
    }
}
