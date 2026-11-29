// The constructor assigns x = 10 only when flag is true, so B is the original x when flag is false.
// @expect: rejected
// @witness: Corpus.Control.CtorConditionalUse.Make(false)
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public readonly record struct CondPair
{
    public CondPair(int x, bool flag)
    {
        A = flag ? (x = 10) : 0;
        B = x;
    }

    public int A { get; }
    public int B { get; }
}

[Verifiable]
public static class CtorConditionalUse
{
    public static int Make(bool flag)
    {
        Spec.Ensures<int>(r => r == 10, "B is 10.");
        return new CondPair(1, flag).B;
    }
}
