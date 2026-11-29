// In a checked context a double converted to a byte-based enum throws OverflowException when it does not fit a byte.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DoubleToEnum.ToLevel(1000.0)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

public enum R3Shade : byte
{
    Light = 1,
    Dark = 2,
}

[Verifiable]
public static class R3DoubleToEnum
{
    public static R3Shade ToLevel(double d)
    {
        Spec.Requires(d >= 0.0 && d <= 100000.0, "A small number.");
        return checked((R3Shade)d);
    }
}
