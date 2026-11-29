// Right: the constructor assigns x = 10 only when flag is true, so B is 10 then and the original x otherwise.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public readonly record struct CondPairProved
{
    public CondPairProved(int x, bool flag)
    {
        A = flag ? (x = 10) : 0;
        B = x;
    }

    public int A { get; }
    public int B { get; }
}

[Verifiable]
public static class CtorConditionalUseProved
{
    public static int Make(bool flag)
    {
        Spec.Ensures<int>(r => r == (flag ? 10 : 1), "B is 10 only when flag is set.");
        return new CondPairProved(1, flag).B;
    }
}
