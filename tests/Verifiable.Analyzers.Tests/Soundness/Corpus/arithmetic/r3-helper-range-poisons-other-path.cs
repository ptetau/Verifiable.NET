// Inc's body x + 1 is followed into the caller, and it is only called where x < int.MaxValue; assuming its result is
// an int on every path would rule out x == int.MaxValue everywhere.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3HelperPoison.Step(int.MaxValue)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3HelperPoison
{
    public static int Inc(int x)
    {
        Spec.Requires(x < int.MaxValue, "Room for one more.");
        return x + 1;
    }

    public static int Step(int x)
    {
        Spec.Ensures<int>(r => r != 999, "Never 999.");
        if (x < int.MaxValue)
        {
            return Inc(x) > x ? 1 : 2;
        }

        return 999;
    }
}
