// #315 control: a static initializer that calls verified code with nothing to check at the call (a static method with no
// precondition, taking an int) only computes a value, so reading the field still proves.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SpHolder
{
    public static readonly int X = SpMath.Clamp(4) + 1;
}

[Verifiable]
public static class SpMath
{
    public static int Clamp(int d)
    {
        Spec.Ensures<int>(r => r >= 0 && r <= 100, "Between 0 and 100.");
        return d < 0 ? 0 : d > 100 ? 100 : d;
    }
}

[Verifiable]
public static class SpDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Returns one.");
        return SpHolder.X > 0 ? 1 : 1;
    }
}
