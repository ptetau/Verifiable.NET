// At 2^24 the next float is 2 away, so f + 1f rounds back to f.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3FloatAdd.Next(16777216f)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3FloatAdd
{
    public static float Next(float f)
    {
        Spec.Requires(f >= 0f && f <= 100000000f, "Not negative, not huge.");
        Spec.Ensures<float>(r => r > f, "Adding one makes it bigger.");
        return f + 1f;
    }
}
