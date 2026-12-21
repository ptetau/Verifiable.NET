// `float.Clamp` (not `Math.Clamp`) returns NaN when a bound is NaN on .NET 10 and later, so "never NaN" is false there; it must not be proved (#381).
// The witnesses are wrong only on .NET 10 and later; the test project targets net10.0 (on .NET 8 and 9 the clamp is Math.Clamp).
// @expect: rejected
// @witness: Corpus.Arithmetic.FloatClampNanBound.IsNaNResult()
using System;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class FloatClampNanBound
{
    public static bool IsNaNResult()
    {
        Spec.Ensures<bool>(r => !r, "the clamp is never NaN");
        return float.IsNaN(float.Clamp(float.MaxValue, float.Epsilon, float.NaN));
    }
}
