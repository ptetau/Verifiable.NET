// new R3Box(x + 1) is only built where x < int.MaxValue; assuming the read of its X is an int on every path would
// rule out x == int.MaxValue everywhere and make the last return look unreachable.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3PropertyPoison.Step(int.MaxValue)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public sealed record R3Box(int X);

[Verifiable]
public static class R3PropertyPoison
{
    public static int Step(int x)
    {
        Spec.Ensures<int>(r => r != 999, "Never 999.");
        if (x < int.MaxValue)
        {
            return new R3Box(x + 1).X > x ? 1 : 2;
        }

        return 999;
    }
}
