// Right: (flag ? ref x : ref y) = 42 writes exactly one of x and y, the one flag picks.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class RefConditionalProved
{
    public static int ReadX(bool flag)
    {
        Spec.Ensures<int>(r => r == (flag ? 42 : 0), "x changes only when flag picks it.");
        var x = 0;
        var y = 0;
        (flag ? ref x : ref y) = 42;
        return x;
    }

    public static int ReadY(bool flag)
    {
        Spec.Ensures<int>(r => r == (flag ? 0 : 42), "y changes only when flag picks it.");
        var x = 0;
        var y = 0;
        (flag ? ref x : ref y) = 42;
        return y;
    }
}
