// float arithmetic rounds at each step: 1f + 1e8f is 1e8f (floats there are 8 apart), so (a + b) - b is 0, not a.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3FloatSteps.AddThenSubtract(1f, 100000000f)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3FloatSteps
{
    public static float AddThenSubtract(float a, float b)
    {
        Spec.Requires(a == 1f && b == 100000000f, "One and a hundred million.");
        Spec.Ensures<float>(r => r == a, "Adding and taking away b leaves a.");
        return (a + b) - b;
    }
}
