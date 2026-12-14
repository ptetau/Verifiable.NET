// #349 control: conversions inside tuples and deconstructions that run checked code are proved: a [Verifiable] operator
// whose precondition holds at each element (the operator's own result is not known: it states no postcondition), a nested deconstruction, a widening, and a checked narrowing whose input is in
// range.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

[Verifiable]
public readonly record struct TvP(int V)
{
    public static implicit operator TvP(int v)
    {
        Spec.Requires(v > 0, "A TvP is made from a positive number.");
        return new TvP(v);
    }
}

[Verifiable]
public static class TvDemo
{
    public static int Convert(int x)
    {
        Spec.Requires(x > 0, "Positive.");
        Spec.Ensures<int>(r => r == 1, "The operator's precondition holds for each element.");
        (int, int) t = (x, 1);
        (TvP, int) u = t;
        return 1;
    }

    public static int Deconstruct(int x)
    {
        Spec.Requires(x > 0, "Positive.");
        Spec.Ensures<int>(r => r == x, "The deconstruction keeps the items it does not convert.");
        (int, (int, int)) t = (x, (x, 2));
        (int a, (TvP b, int c)) = t;
        return a;
    }

    public static long Widen(int x)
    {
        Spec.Ensures<long>(r => r == x, "A widening keeps the number.");
        (int, int) t = (x, 1);
        (long, long) u = t;
        return u.Item1;
    }

    public static int Narrow(int x)
    {
        Spec.Requires(x >= 0 && x <= 255, "Fits in a byte.");
        Spec.Ensures<int>(r => r == x, "A narrowing of a value in range keeps it.");
        (int, int) t = (x, 1);
        var u = checked(((byte, int))t);
        return u.Item1;
    }
}
