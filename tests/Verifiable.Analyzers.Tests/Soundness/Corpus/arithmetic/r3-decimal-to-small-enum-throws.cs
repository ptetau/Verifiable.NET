// A decimal converted to a byte-based enum throws OverflowException when it does not fit a byte, in every context.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3DecimalToEnum.ToLevel(1000m)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

public enum R3Level : byte
{
    Low = 1,
    High = 2,
}

[Verifiable]
public static class R3DecimalToEnum
{
    public static R3Level ToLevel(decimal d)
    {
        Spec.Requires(d >= 0m, "Not negative.");
        return (R3Level)d;
    }
}
