// int.Abs(x) is only evaluated where x != int.MinValue; assuming its result is an int on every path would rule out
// x == int.MinValue everywhere and make the flag branch look unreachable.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3AbsPoison.ViaIntAbs(int.MinValue, true)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3AbsPoison
{
    public static int ViaIntAbs(int x, bool flag)
    {
        Spec.Ensures<int>(r => r == 1, "Always one.");
        if (!flag && x != int.MinValue)
        {
            return int.Abs(x) >= 0 ? 1 : 2;
        }

        if (flag && x == int.MinValue)
        {
            return 999;
        }

        return 1;
    }
}
