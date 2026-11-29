// Correct: a derived positional record passes A straight to its base, so `new` stores each argument in the field named like it.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record DrnBase(int A);

[Verifiable]
public sealed record DrnLeaf(int A, int B) : DrnBase(A);

[Verifiable]
public static class DerivedRecordNew
{
    public static int Sum(int a, int b)
    {
        Spec.Requires(a >= 0 && a <= 1000 && b >= 0 && b <= 1000, "Small values.");
        Spec.Ensures<int>(r => r == a + b, "A and B hold the arguments.");
        var leaf = new DrnLeaf(a, b);
        return leaf.A + leaf.B;
    }

    public static bool Equal(int a, int b)
    {
        Spec.Ensures<bool>(r => r, "Two leaves built alike are equal.");
        return new DrnLeaf(a, b) == new DrnLeaf(a, b);
    }
}
