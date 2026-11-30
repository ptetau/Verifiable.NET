// Under [CheckedArithmetic] Length + 1 never overflows: no .NET array is longer than Array.MaxLength (0x7FFFFFC7).
// A sum of two bounded sizes does not overflow either.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedLengthPlusOne
{
    public static int Next(ImmutableArray<int> xs)
    {
        Spec.Requires(!xs.IsDefault, "An array.");
        Spec.Ensures<int>(r => r > 0 && r == xs.Length + 1, "One more than the length.");
        return xs.Length + 1;
    }

    public static int Both(ImmutableList<int> a, ImmutableList<int> b)
    {
        Spec.Requires(a.Count <= 1000000 && b.Count <= 1000000, "Small lists.");
        Spec.Ensures<int>(r => r >= 0 && r <= 2000000, "The total fits.");
        return a.Count + b.Count;
    }
}
