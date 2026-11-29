// (float)0.1 is 0.100000001490116..., which, widened back to double, is not 0.1.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleToFloat.Narrow(0.1)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3DoubleToFloat
{
    public static float Narrow(double d)
    {
        Spec.Requires(d == 0.1, "A tenth.");
        Spec.Ensures<float>(r => r == d, "Narrowing keeps the value.");
        return (float)d;
    }
}
