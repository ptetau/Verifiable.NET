// #315: SiHolder's static field initializer calls a [Verifiable] method with an argument its Spec.Requires forbids.
// Static initialization only computes values, so the rule let any call of verified code through; but a precondition is
// checked at a call the prover lowers, and this one it never lowers. Reading SiHolder.X runs the initializer, which divides
// by zero. F() throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.SiDemo.F()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SiHolder
{
    public static readonly int X = SiMath.Div(0);
}

[Verifiable]
public static class SiMath
{
    public static int Div(int d)
    {
        Spec.Requires(d != 0, "The divisor is not zero.");
        return 10 / d;
    }
}

[Verifiable]
public static class SiDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: reading SiHolder.X divides by zero.");
        return SiHolder.X > 0 ? 1 : 1;
    }
}
