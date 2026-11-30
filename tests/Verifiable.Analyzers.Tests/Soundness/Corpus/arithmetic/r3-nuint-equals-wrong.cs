// nuint.Equals compares the whole value: a value above uint.MaxValue is not equal to its low 32 bits.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3NuintEqualsWrong.SameLow((nuint)4294967296)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NuintEqualsWrong
{
    public static bool SameLow(nuint a)
    {
        Spec.Ensures<bool>(r => r, "Equals its low 32 bits.");
        return a.Equals((nuint)(uint)a);
    }
}
